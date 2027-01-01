using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;

namespace HealthDashboard;

internal static class StravaEndpoints
{
    internal const string Inbox = "/api/strava/inbox";
    private const int FileLimit = 8 * 1024 * 1024;
    private const int MessageLimit = 128 * 1024;

    internal static void Map(WebApplication app, DashboardSettings settings)
    {
        var protector = app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("Strava.import.v1");
        app.MapPost("/api/strava/import", (HttpContext context, HealthAccounts accounts) =>
            DashboardUser.From(context.User, settings) is { } user
                ? ImportAsync(context, accounts, user.Owner, null)
                : Task.FromResult(Results.Unauthorized()));
        app.MapPost("/api/strava/clear", (HttpContext context, HealthAccounts accounts) =>
            ChangeAsync(context, accounts, "clear"));
        app.MapPost("/api/strava/key", (HttpContext context, HealthAccounts accounts) =>
            ChangeAsync(context, accounts, "issue"));
        app.MapPost("/api/strava/revoke", (HttpContext context, HealthAccounts accounts) =>
            ChangeAsync(context, accounts, "revoke"));

        Task<IResult> ChangeAsync(HttpContext context, HealthAccounts accounts, string action) =>
            DashboardUser.From(context.User, settings) is { } user
                ? accounts.ChangeStravaAsync(user.Owner, action, protector, context.RequestAborted)
                : Task.FromResult(Results.Unauthorized());

        // Server-to-server delivery has no browser session or user-supplied destination account.
        app.MapMethods(Inbox, [HttpMethods.Head, HttpMethods.Post], async Task<IResult> (HttpContext context, HealthAccounts accounts) =>
        {
            var request = context.Request;
            var auth = request.Headers.Authorization.ToString();
            if (!settings.Configured || request.Headers.ContainsKey("Origin") || auth.Length > 1024 ||
                !auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return Results.Unauthorized();
            string[] parts;
            try { parts = protector.Unprotect(auth[7..]).Split(':'); }
            catch (CryptographicException) { return Results.Unauthorized(); }
            if (parts is not [var owner, var value] || !Guid.TryParseExact(value, "N", out var inbox) ||
                !accounts.ReceivesStrava(owner, inbox)) return Results.Unauthorized();
            if (HttpMethods.IsHead(request.Method)) return Results.NoContent();
            return await ImportAsync(context, accounts, owner, inbox);
        });
    }

    private static async Task<IResult> ImportAsync(HttpContext context, HealthAccounts accounts, string owner, Guid? inbox)
    {
        var request = context.Request;
        var ct = context.RequestAborted;
        var limit = inbox == null ? FileLimit : MessageLimit;
        if (request.ContentLength > limit) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
            size.MaxRequestBodySize = limit;
        if (inbox != null && !request.HasJsonContentType())
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        using var buffer = new MemoryStream();
        var block = new byte[16 * 1024];
        int read;
        while ((read = await request.Body.ReadAsync(block, ct)) > 0)
        {
            if (buffer.Length + read > limit) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            buffer.Write(block, 0, read);
        }
        try
        {
            ReadOnlyMemory<byte> input = buffer.GetBuffer().AsMemory(0, (int)buffer.Length);
            if (inbox != null)
            {
                using var body = JsonDocument.Parse(input, new() { AllowDuplicateProperties = false, MaxDepth = 6 });
                if (body.RootElement.ValueKind == JsonValueKind.Object &&
                    body.RootElement.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
                    input = Encoding.UTF8.GetBytes(message.GetString()!);
                else if (body.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException();
            }
            var activities = StravaImport.Read(input);
            return await accounts.ImportStravaAsync(owner, inbox, activities, ct);
        }
        catch (Exception e) when (e is InvalidDataException or JsonException)
        {
            return Results.BadRequest(new { error = "Use a Strava activities.csv or an Agent Automation JSON activity list. No workouts were changed." });
        }
    }
}
