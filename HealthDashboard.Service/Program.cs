using System.Net;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.FileProviders;

namespace HealthDashboard;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var probe = args is ["--health-probe"];
        var builder = WebApplication.CreateBuilder(probe ? [] : args);
        var settings = new DashboardSettings(builder.Configuration);
        var port = builder.Configuration["HTTP_PORTS"]?.Split(';')[0] ?? "3000";
        if (probe)
            return await ProbeAsync(settings.Mount, port);
        if (builder.Configuration["urls"] == null && builder.Configuration["HTTP_PORTS"] == null)
            builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
        await using var app = Build(builder, settings);
        await app.RunAsync();
        return 0;
    }

    internal static WebApplication Build(WebApplicationBuilder builder, DashboardSettings settings)
    {
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning)
            .AddFilter("Microsoft.AspNetCore.Authentication", LogLevel.Critical)
            .AddFilter("System.Net.Http.HttpClient", LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 8192;
        });
        var services = builder.Services;
        services.AddSingleton(settings);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<AccountStore>();
        services.AddSingleton<GoogleTokens>();
        services.AddSingleton<HealthAccounts>();
        services.AddSingleton<SyncWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<SyncWorker>());
        RegisterClient(services, "oauth", "https://oauth2.googleapis.com/", settings);
        RegisterClient(services, "health", "https://health.googleapis.com/v4/", settings);
        RegisterClient(services, "withings", "https://wbsapi.withings.net/", settings);
        services.AddHttpClient("endurain", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(12);
            client.MaxResponseContentBufferSize = 8 * 1024 * 1024;
        }).RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() => EndurainTransport.Create(settings));
        GoogleSignIn.Register(services, settings);

        var app = builder.Build();
        var mount = settings.Mount;
        if (mount.Length > 0)
        {
            app.Use(async (context, next) =>
            {
                if (!context.Request.Path.StartsWithSegments(mount, StringComparison.Ordinal))
                    context.Response.StatusCode = 404;
                else if (context.Request.Path == mount)
                    context.Response.Redirect(mount + "/" + context.Request.QueryString);
                else
                    await next();
            });
            app.UsePathBase(mount);
        }
        app.Use(async (context, next) =>
        {
            var headers = context.Response.Headers;
            headers.CacheControl = "private, no-store";
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "same-origin";
            headers.ContentSecurityPolicy = "default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: https://tile.openstreetmap.org; font-src 'self' data:; " +
                "base-uri 'none'; frame-ancestors 'none'; form-action 'self' https://accounts.google.com; object-src 'none'";
            var request = context.Request;
            if (HttpMethods.IsPost(request.Method) && request.Path != StravaEndpoints.Inbox &&
                (request.Headers.Origin.ToString() != settings.Origin ||
                (request.Path != "/api/google/connect" && request.Headers["X-Dashboard-Request"].ToString() != "1")))
            {
                context.Response.StatusCode = 403;
                await context.Response.WriteAsJsonAsync(new { error = "Use the dashboard's configured web address." });
                return;
            }
            try { await next(); }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
            catch (Exception e)
            {
                app.Logger.LogWarning("Dashboard request failed: {ErrorType}", e.GetType().Name);
                if (context.Response.HasStarted)
                {
                    context.Abort();
                    return;
                }
                context.Response.StatusCode = e is BadHttpRequestException bad ? bad.StatusCode : 500;
                await context.Response.WriteAsJsonAsync(new { error = "The dashboard could not complete this request." });
            }
        });
        var webRoot = app.Environment.WebRootPath ??
            Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "../client/dist"));
        if (Directory.Exists(webRoot))
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = new PhysicalFileProvider(webRoot),
                OnPrepareResponse = file =>
                {
                    if (file.File.Name is "favicon.ico" or "favicon.png" or "apple-touch-icon.png" or "share.png")
                        file.Context.Response.Headers.CacheControl = "public, max-age=86400";
                }
            });
        app.UseRouting();
        app.UseAuthentication();
        var siteUrl = WebUtility.HtmlEncode(settings.Origin + mount + "/");
        const string title = "Health Dashboard";
        const string description = "Explore activity, sleep, heart rate and workouts in a private dashboard for Google Health, Withings and Endurain.";
        const string imageAlt = "Health Dashboard with a multicolor heart and a hiker on a lakeside trail at sunrise.";
        var shell = $"""
            <!doctype html>
            <html lang="en">
              <head>
                <meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <meta name="robots" content="noindex,nofollow">
                <title>{title}</title>
                <meta name="description" content="{description}">
                <link rel="icon" href="{mount}/favicon.ico" sizes="16x16 24x24 32x32 48x48 64x64">
                <link rel="icon" href="{mount}/favicon.png" type="image/png" sizes="96x96">
                <link rel="apple-touch-icon" href="{mount}/apple-touch-icon.png" sizes="180x180">
                <meta property="og:type" content="website">
                <meta property="og:site_name" content="{title}">
                <meta property="og:title" content="{title}">
                <meta property="og:description" content="{description}">
                <meta property="og:url" content="{siteUrl}">
                <meta property="og:image" content="{siteUrl}share.png">
                <meta property="og:image:type" content="image/png">
                <meta property="og:image:width" content="1200">
                <meta property="og:image:height" content="630">
                <meta property="og:image:alt" content="{imageAlt}">
                <meta name="twitter:card" content="summary_large_image">
                <meta name="twitter:title" content="{title}">
                <meta name="twitter:description" content="{description}">
                <meta name="twitter:image" content="{siteUrl}share.png">
                <meta name="twitter:image:alt" content="{imageAlt}">
                <link rel="stylesheet" href="{mount}/app.css">
                <script type="module" src="{mount}/app.js"></script>
              </head>
              <body>
                <div id="root" data-base-path="{mount}"></div>
                <noscript>Enable JavaScript to use the dashboard.</noscript>
              </body>
            </html>
            """;
        foreach (var path in new[] { "/", "/today", "/fitness", "/fitness/workouts", "/sleep", "/health", "/profile" })
            app.MapMethods(path, [HttpMethods.Get, HttpMethods.Head], () => Results.Content(shell, "text/html; charset=utf-8"));
        app.MapGet("/api/version", () => new { version = HealthAccounts.Version });
        app.MapGet("/api/dashboard", (HttpContext context, HealthAccounts accounts, SyncWorker worker) =>
        {
            var user = DashboardUser.From(context.User, settings);
            return accounts.View(user, sync: worker.State(user?.Owner));
        });
        app.MapGet("/api/sync/status", (HttpContext context, SyncWorker worker, HealthAccounts accounts, bool? brief) =>
        {
            var user = DashboardUser.From(context.User, settings);
            return accounts.SyncStatus(user?.Owner, worker.State(user?.Owner), brief == true);
        });
        app.MapPost("/api/sync/stop", IResult (HttpContext context, SyncWorker worker, HealthAccounts accounts, StopSyncRequest request) =>
        {
            var user = DashboardUser.From(context.User, settings);
            if (user == null) return SignInRequired();
            if (request.Source is not ("google" or "withings" or "endurain") || request.Id == Guid.Empty)
                return Results.BadRequest(new { error = "Choose a running sync." });
            worker.Stop(user.Owner, request);
            return Results.Json(accounts.View(user, sync: worker.State(user.Owner)));
        });
        app.MapPost("/api/sync/settings", async Task<IResult> (HttpContext context, HealthAccounts accounts, SyncSettingsRequest request) =>
        {
            var user = DashboardUser.From(context.User, settings);
            if (user == null) return SignInRequired();
            if (request.LookbackDays is < 0 or > DashboardSettings.MaxSyncLookbackDays)
                return Results.BadRequest(new { error = $"Choose 0 to {DashboardSettings.MaxSyncLookbackDays} days back." });
            if (!await accounts.SaveSyncLookbackAsync(user.Owner, request.LookbackDays, context.RequestAborted))
                return Results.Conflict(new { error = "Connect Google Health before saving sync settings." });
            return Results.NoContent();
        });
        app.MapPost("/api/google/connect", GoogleSignIn.Start);
        app.MapPost("/api/providers", (HttpContext context, HealthAccounts accounts, SyncWorker worker, HealthAccounts.ProviderRequest request) =>
            DashboardUser.From(context.User, settings) is { } user
                ? accounts.SelectProvidersAsync(user.Owner, request, worker, context.RequestAborted)
                : Task.FromResult(SignInRequired()));
        WithingsEndpoints.Map(app, settings);
        StravaEndpoints.Map(app, settings);
        StepLeaderboard.Map(app, settings);
        app.MapPost("/api/workouts/route", (HttpContext context, HealthAccounts accounts, WorkoutRequest request) =>
            GoogleWorkoutAsync(context, accounts, settings, request, false));
        app.MapPost("/api/workouts/telemetry", (HttpContext context, HealthAccounts accounts, WorkoutRequest request) =>
            GoogleWorkoutAsync(context, accounts, settings, request, true));
        app.MapPost("/api/endurain/connect", async Task<IResult> (HttpContext context, HealthAccounts accounts, SyncWorker worker, EndurainConnection connection) =>
        {
            var user = DashboardUser.From(context.User, settings);
            if (user == null) return SignInRequired();
            if (!EndurainTransport.Allowed(connection.BaseUrl, settings))
                return Results.BadRequest(new { error = "Use the permitted HTTPS address of your Endurain site." });
            if (connection.ApiKey is not { Length: >= 16 and <= 256 } ||
                !connection.ApiKey.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
                return Results.BadRequest(new { error = "Enter an Endurain API key with activities:read access." });
            return await EndurainAsync(context, async ct =>
            {
                if (!await accounts.SetEndurainAsync(user.Owner, connection, ct))
                    return Results.Conflict(new { error = "Sign in to the dashboard first." });
                _ = worker.StartEndurainAsync(user.Owner);
                return Results.NoContent();
            });
        });
        app.MapPost("/api/endurain/sync", IResult (HttpContext context, HealthAccounts accounts, SyncWorker worker, SourceSyncRequest? options) =>
        {
            var user = DashboardUser.From(context.User, settings);
            if (user == null) return SignInRequired();
            if (!accounts.ValidImport(user.Owner, options))
                return Results.BadRequest(new { error = "Match Google Health or choose an import start between Jan 1, 1970 and today." });
            if (!accounts.CanSyncEndurain(user.Owner))
                return Results.Conflict(new { error = "Connect Endurain in Profile first." });
            var task = worker.TryStartEndurain(user.Owner, options);
            if (task == null)
                return Results.Conflict(new { error = "Endurain is already syncing. Change the range after it finishes." });
            var pending = !task.IsCompleted;
            return Results.Json(accounts.View(user, sync: worker.State(user.Owner)), statusCode: pending ? 202 : 200);
        });
        app.MapPost("/api/endurain/disconnect", async Task<IResult> (HttpContext context, HealthAccounts accounts) =>
        {
            var user = DashboardUser.From(context.User, settings);
            if (user == null) return SignInRequired();
            await accounts.SetEndurainAsync(user.Owner, null, context.RequestAborted);
            return Results.NoContent();
        });
        app.MapPost("/api/workouts/endurain", async Task<IResult> (HttpContext context, HealthAccounts accounts, WorkoutRequest request) =>
        {
            var user = DashboardUser.From(context.User, settings);
            if (user == null) return SignInRequired();
            return await EndurainAsync(context, async ct =>
                Results.Json(new { activity = await accounts.FindEndurainAsync(user.Owner, request.Id, ct) }));
        });
        app.MapPost("/api/workouts/links", async Task<IResult> (HttpContext context, HealthAccounts accounts, LinkRequest request) =>
        {
            var user = DashboardUser.From(context.User, settings);
            if (user == null) return SignInRequired();
            if (request.Links == null || !request.Links.IsValid())
                return Results.BadRequest(new { error = "Use the full Strava or Endurain activity URL." });
            if (!await accounts.SaveWorkoutLinksAsync(user.Owner, request.Id, request.Links, context.RequestAborted))
                return Results.NotFound(new { error = "Workout not found. Sync now to refresh your workouts." });
            return Results.NoContent();
        });
        app.MapPost("/api/layout", async Task<IResult> (HttpContext context, HealthAccounts accounts, DashboardLayout layout) =>
        {
            var user = DashboardUser.From(context.User, settings);
            if (user == null) return SignInRequired();
            if (!layout.IsValid()) return Results.BadRequest(new { error = "Check the selected metrics and goals." });
            if (!await accounts.UpdateDashboardAsync(user.Owner, layout, null, context.RequestAborted))
                return Results.Conflict(new { error = "Connect Google Health before saving a dashboard." });
            return Results.NoContent();
        });
        app.MapPost("/api/android-readings", async Task<IResult> (HttpContext context, HealthAccounts accounts, AndroidReadings readings) =>
        {
            var user = DashboardUser.From(context.User, settings);
            if (user == null) return SignInRequired();
            if (!readings.IsValid() || !await accounts.UpdateDashboardAsync(user.Owner, null, readings, context.RequestAborted))
                return Results.BadRequest(new { error = "Check the date, values, and your Google Health connection." });
            return Results.NoContent();
        });
        app.MapPost("/api/logout", async (HttpContext context) =>
        {
            await context.SignOutAsync();
            return Results.Ok();
        });
        app.MapPost("/api/sync", async Task<IResult> (HttpContext context, HealthAccounts accounts, SyncWorker worker, SyncRequest? request) =>
        {
            var user = DashboardUser.From(context.User, settings);
            if (user == null)
                return SignInRequired();
            if (!accounts.ValidImport(user.Owner, request))
                return Results.BadRequest(new { error = "Choose an import start between Jan 1, 1970 and today." });
            if (request is { ResumeHistory: true, ChangesHistory: true } or { RestartHistory: true, RecheckWorkouts: true })
                return Results.BadRequest(new { error = "Choose one history action at a time." });
            var run = request is { ChangesHistory: true } or { ResumeHistory: true }
                ? worker.TryStartHistory(user.Owner, request) : worker.StartSyncAsync(user.Owner);
            if (run == null)
                return Results.Conflict(new { error = "A sync is already running. Change history after it finishes." });
            if (!run.IsCompleted && context.Request.Headers["Prefer"] != "respond-async")
                await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(3), context.RequestAborted));
            var pending = !run.IsCompleted;
            return Results.Json(accounts.View(user, sync: worker.State(user.Owner)), statusCode: pending ? 202 : 200);
        });
        app.MapPost("/api/google/disconnect", async Task<IResult> (HttpContext context, HealthAccounts accounts) =>
        {
            var user = DashboardUser.From(context.User, settings);
            if (user == null)
                return SignInRequired();
            var revoked = await accounts.DisconnectAsync(user.Owner, context.RequestAborted);
            await context.SignOutAsync();
            return Results.Json(accounts.View(null, revoked ? null :
                "Local data deleted. Remove this app's access in your Google Account to finish disconnecting."));
        });
        return app;
    }

    private static IResult SignInRequired() =>
        Results.Json(new { error = "Please sign in again." }, statusCode: 401);

    private sealed record WorkoutRequest(string Id);
    private sealed record LinkRequest(string Id, WorkoutLinks Links);
    private sealed record SyncSettingsRequest([property: System.Text.Json.Serialization.JsonRequired] int? LookbackDays);

    private static async Task<IResult> EndurainAsync(HttpContext context, Func<CancellationToken, Task<IResult>> action)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try { return await action(timeout.Token); }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or
            OperationCanceledException or System.Text.Json.JsonException)
        {
            context.RequestAborted.ThrowIfCancellationRequested();
            var error = e switch
            {
                HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized } =>
                    "Endurain rejected the key. Check its expiration and activities:read permission in Profile.",
                HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } =>
                    "Endurain’s request limit was reached. Try again later.",
                OperationCanceledException => "Endurain took too long to respond. Try again later.",
                _ => "Could not read Endurain. Check the HTTPS site address and that the dashboard can reach its v1 API."
            };
            return Results.Json(new { error }, statusCode: 502);
        }
    }

    private static async Task<IResult> GoogleWorkoutAsync(HttpContext context, HealthAccounts accounts,
        DashboardSettings settings, WorkoutRequest request, bool telemetry)
    {
        var user = DashboardUser.From(context.User, settings);
        if (user == null) return SignInRequired();
        try
        {
            var route = await accounts.ReadGoogleWorkoutAsync(user.Owner, request.Id, telemetry, context.RequestAborted);
            return route == null
                ? Results.NotFound(new { error = "Workout not found. Sync now to refresh your workouts." })
                : Results.Json(route);
        }
        catch (HttpRequestException e) when (e is GoogleTokens.ReconnectException ||
            e.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            return Results.Json(new { error = telemetry
                ? "Reconnect Google Health and check Activity, Heart metrics and Workout routes."
                : "Reconnect Google Health and allow Activity and Workout routes." }, statusCode: 403);
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return Results.Json(new { error = "Google’s request limit was reached. Try again later." }, statusCode: 429);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or System.Xml.XmlException
            or OperationCanceledException or System.Text.Json.JsonException)
        {
            context.RequestAborted.ThrowIfCancellationRequested();
            return Results.Json(new { error = "Could not load workout details from Google Health. Try again later." }, statusCode: 502);
        }
    }

    private static void RegisterClient(IServiceCollection services, string name, string address, DashboardSettings settings) =>
        services.AddHttpClient(name, client =>
        {
            client.BaseAddress = new Uri(address);
            client.Timeout = TimeSpan.FromSeconds(settings.GoogleTimeoutSeconds);
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All
        });

    private static async Task<int> ProbeAsync(string mount, string port)
    {
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };
        try
        {
            var version = await http.GetFromJsonAsync<Dictionary<string, string>>($"http://127.0.0.1:{port}{mount}/api/version");
            return version?.GetValueOrDefault("version") == HealthAccounts.Version ? 0 : 1;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            return 1;
        }
    }
}
