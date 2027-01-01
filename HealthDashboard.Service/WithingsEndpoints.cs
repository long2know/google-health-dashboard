namespace HealthDashboard;

internal static class WithingsEndpoints
{
    private const string Cookie = "HealthDashboard.Withings";
    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    internal static void Map(WebApplication app, DashboardSettings settings)
    {
        var callback = "/oauth/withings/callback";
        var path = settings.Mount + callback;
        var root = settings.Mount + "/?connection=";
        app.MapPost("/api/withings/connect", async Task<IResult> (HttpContext context, HealthAccounts accounts) =>
        {
            var user = DashboardUser.From(context.User, settings);
            if (user == null) return Results.Unauthorized();
            if (!settings.WithingsConfigured)
                return Results.Conflict(new { error = "Configure the Withings client on this server first." });
            var pending = await accounts.StartWithingsAsync(user.Owner, context.RequestAborted);
            if (pending == null) return Results.Conflict(new { error = "Sign in to the dashboard first." });
            context.Response.Cookies.Append(Cookie, pending.Value.State, new CookieOptions
            {
                Path = path, HttpOnly = true, SameSite = SameSiteMode.Lax, MaxAge = Lifetime,
                Secure = settings.Origin.StartsWith("https:", StringComparison.Ordinal)
            });
            return Results.Ok(new { url = pending.Value.Url });
        });
        app.MapGet(callback, async Task<IResult> (HttpContext context, HealthAccounts accounts, SyncWorker worker) =>
        {
            var user = DashboardUser.From(context.User, settings);
            var query = context.Request.Query;
            var state = query["state"].ToString();
            if (user == null || !settings.WithingsConfigured || state.Length == 0 ||
                state != context.Request.Cookies[Cookie]) return Results.Redirect(root + "withings-failed");
            context.Response.Cookies.Delete(Cookie, new CookieOptions { Path = path });
            var code = query.ContainsKey("error") ? null : query["code"].ToString();
            var result = await accounts.FinishWithingsAsync(user.Owner, state, code, context.RequestAborted);
            if (result == "withings-connected") _ = worker.StartWithingsAsync(user.Owner);
            return Results.Redirect(root + result);
        });
        app.MapPost("/api/withings/sync", IResult (HttpContext context, HealthAccounts accounts, SyncWorker worker, SourceSyncRequest? options) =>
        {
            var user = DashboardUser.From(context.User, settings);
            if (user == null) return Results.Unauthorized();
            if (!accounts.ValidImport(user.Owner, options))
                return Results.BadRequest(new { error = "Match Google Health or choose an import start between Jan 1, 1970 and today." });
            if (!accounts.CanSyncWithings(user.Owner))
                return Results.Conflict(new { error = "Connect Withings in Profile first." });
            var run = worker.TryStartWithings(user.Owner, options);
            if (run == null)
                return Results.Conflict(new { error = "Withings is already syncing. Change the range after it finishes." });
            var pending = !run.IsCompleted;
            return Results.Json(accounts.View(user, sync: worker.State(user.Owner)), statusCode: pending ? 202 : 200);
        });
        app.MapPost("/api/withings/disconnect", async Task<IResult> (HttpContext context, HealthAccounts accounts, SyncWorker worker) =>
        {
            var user = DashboardUser.From(context.User, settings);
            if (user == null) return Results.Unauthorized();
            await accounts.DisconnectWithingsAsync(user.Owner, context.RequestAborted);
            return Results.Ok(accounts.View(user, sync: worker.State(user.Owner)));
        });
    }
}
