using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace HealthDashboard;

internal sealed record DashboardUser(string Owner, string Email)
{
    internal static DashboardUser? From(ClaimsPrincipal? principal, DashboardSettings settings)
    {
        var subject = principal?.FindFirstValue("sub");
        var email = principal?.FindFirstValue("email");
        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(email) ||
            !settings.Configured || !settings.Allows(email))
            return null;
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(subject))), email);
    }
}

internal static class GoogleSignIn
{
    internal const string Scheme = "Google";
    private const string Zone = "timeZone";
    private const string Owner = "owner";

    internal static void Register(IServiceCollection services, DashboardSettings settings)
    {
        var root = settings.Mount + "/";
        var secure = settings.Origin.StartsWith("https:", StringComparison.Ordinal)
            ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
        services.AddDataProtection().SetApplicationName("HealthDashboard" + settings.Mount)
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(Path.GetDirectoryName(settings.SqlitePath)!, "keys")));
        var auth = services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.Cookie.Name = "HealthDashboard.Session";
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Lax;
                options.Cookie.SecurePolicy = secure;
                options.Cookie.Path = root;
                options.ExpireTimeSpan = TimeSpan.FromDays(14);
                options.Events.OnValidatePrincipal = context =>
                {
                    if (DashboardUser.From(context.Principal, settings) == null)
                        context.RejectPrincipal();
                    return Task.CompletedTask;
                };
            });
        if (!settings.Configured)
            return;

        auth.AddOpenIdConnect(Scheme, options =>
        {
            options.Authority = "https://accounts.google.com";
            options.ClientId = settings.ClientId;
            options.ClientSecret = settings.ClientSecret;
            options.CallbackPath = DashboardSettings.Callback;
            options.ResponseType = OpenIdConnectResponseType.Code;
            options.ResponseMode = OpenIdConnectResponseMode.Query;
            options.UsePkce = true;
            options.MapInboundClaims = false;
            options.SaveTokens = false;
            options.Scope.Clear();
            options.Scope.Add("openid");
            options.Scope.Add("email");
            foreach (var scope in GoogleScopes.Standard)
                options.Scope.Add(scope);
            options.CorrelationCookie.SameSite = options.NonceCookie.SameSite = SameSiteMode.Lax;
            options.CorrelationCookie.SecurePolicy = options.NonceCookie.SecurePolicy = secure;
            options.Events.OnRedirectToIdentityProvider = context =>
            {
                context.ProtocolMessage.RedirectUri = settings.RedirectUri;
                context.ProtocolMessage.SetParameter("access_type", "offline");
                if (context.Properties.Items.TryGetValue("optionalScopes", out var extra))
                    context.ProtocolMessage.Scope += " " + extra;
                context.ProtocolMessage.Prompt = context.Properties.Items.ContainsKey(Owner) ? "consent" : "select_account";
                return Task.CompletedTask;
            };
            options.Events.OnTokenValidated = context =>
            {
                // Do not persist a grant until the middleware has checked state, nonce and the ID token.
                context.HttpContext.Items[typeof(OpenIdConnectMessage)] = context.TokenEndpointResponse;
                return Task.CompletedTask;
            };
            options.Events.OnTicketReceived = async context =>
            {
                var user = DashboardUser.From(context.Principal, settings);
                var properties = context.Properties!;
                if (user == null || !string.Equals(context.Principal?.FindFirstValue("email_verified"), "true",
                        StringComparison.OrdinalIgnoreCase) ||
                    (properties.Items.TryGetValue(Owner, out var owner) && user.Owner != owner))
                {
                    LogFailure(context.HttpContext, "forbidden");
                    context.HandleResponse();
                    context.Response.Redirect(root + "?connection=forbidden");
                    return;
                }
                var tokens = (OpenIdConnectMessage)context.HttpContext.Items[typeof(OpenIdConnectMessage)]!;
                var accounts = context.HttpContext.RequestServices.GetRequiredService<HealthAccounts>();
                var result = await accounts.LinkAsync(user, properties.Items[Zone]!, tokens,
                    properties.Items.ContainsKey(Owner), context.HttpContext.RequestAborted);
                if (result is not ("connected" or "signed-in"))
                    LogFailure(context.HttpContext, result);
                context.ReturnUri = root + "?connection=" + result;
                properties.Items.Clear();
                properties.IsPersistent = true;
            };
            options.Events.OnRemoteFailure = context =>
            {
                context.HandleResponse();
                var result = context.Request.Query["error"] == "access_denied" ? "denied" : "failed";
                LogFailure(context.HttpContext, result);
                context.Response.Redirect(root + "?connection=" + result);
                return Task.CompletedTask;
            };
        });
    }

    private static void LogFailure(HttpContext context, string reason) =>
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("HealthDashboard.SignIn")
            .LogWarning("Google sign-in did not complete: {Reason}", reason);

    internal static async Task<IResult> Start(HttpContext context, DashboardSettings settings)
    {
        if (!settings.Configured)
            return Results.Json(new { error = "Google sign-in is not configured." }, statusCode: 503);
        if (!context.Request.HasFormContentType)
            return Results.BadRequest();
        var form = await context.Request.ReadFormAsync(context.RequestAborted);
        var zone = form[Zone].ToString();
        if (zone.Length is 0 or > 80 || !TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _))
            zone = "UTC";
        var properties = new AuthenticationProperties();
        properties.Items[Zone] = zone;
        var optional = GoogleScopes.Names.Where(pair => !GoogleScopes.Standard.Contains(pair.Key)
            && form["category"].Contains(pair.Value)).Select(pair => pair.Key);
        var extra = string.Join(' ', optional);
        if (extra.Length > 0)
            properties.Items["optionalScopes"] = extra;
        if (DashboardUser.From(context.User, settings) is { } user)
            properties.Items[Owner] = user.Owner;
        return Results.Challenge(properties, [Scheme]);
    }
}
