using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace Finance.Api.Auth;

/// <summary>
/// BF-22: Resolves the acting username for database audit columns (<c>CreatedBy</c> / <c>UpdatedBy</c>)
/// from the authenticated JWT principal, falling back to <c>"service"</c> for unauthenticated service-to-service calls.
/// </summary>
public static class AuditUser
{
    /// <summary>Default actor recorded when another service calls the API without a user JWT.</summary>
    public const string ServiceActor = "service";

    private static readonly string[] NameClaimTypes =
    {
        ClaimTypes.Name,
        "unique_name",
        "name",
        "preferred_username",
        "sub",
        ClaimTypes.NameIdentifier
    };

    /// <summary>
    /// Resolves the current actor name from an explicit override or the active <see cref="HttpContext"/>,
    /// returning <see cref="ServiceActor"/> (<c>"service"</c>) when no authenticated user token is present.
    /// </summary>
    /// <param name="httpContextAccessor">Optional HTTP context accessor from dependency injection.</param>
    /// <param name="explicitActor">Optional explicit actor name supplied by callers or tests.</param>
    /// <returns>The resolved username or <c>"service"</c>.</returns>
    public static string Resolve(IHttpContextAccessor? httpContextAccessor, string? explicitActor = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitActor))
            return explicitActor.Trim();

        return Resolve(httpContextAccessor?.HttpContext);
    }

    /// <summary>
    /// Resolves the current actor name from an <see cref="HttpContext"/>,
    /// returning <see cref="ServiceActor"/> (<c>"service"</c>) when no user token is present.
    /// </summary>
    /// <param name="context">The active HTTP context, if any.</param>
    /// <returns>The JWT username or <c>"service"</c>.</returns>
    public static string Resolve(HttpContext? context)
    {
        if (context is null)
            return ServiceActor;

        string? fromPrincipal = ExtractFromPrincipal(context.User);
        if (!string.IsNullOrWhiteSpace(fromPrincipal))
            return fromPrincipal;

        // When JWT validation is not configured locally (no Jwt:Key), still read the username
        // if the frontend forwards a Bearer JWT from Registration.
        var config = context.RequestServices?.GetService<IConfiguration>();
        bool jwtValidationEnabled = !string.IsNullOrWhiteSpace(config?["Jwt:Key"]);
        if (!jwtValidationEnabled)
        {
            string? fromBearer = ExtractFromUnverifiedBearerHeader(context.Request);
            if (!string.IsNullOrWhiteSpace(fromBearer))
                return fromBearer;
        }

        return ServiceActor;
    }

    private static string? ExtractFromPrincipal(ClaimsPrincipal? principal)
    {
        if (principal?.Identity?.IsAuthenticated != true)
            return null;

        if (!string.IsNullOrWhiteSpace(principal.Identity.Name))
            return principal.Identity.Name.Trim();

        foreach (string claimType in NameClaimTypes)
        {
            string? value = principal.FindFirst(claimType)?.Value;
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }

        return null;
    }

    private static string? ExtractFromUnverifiedBearerHeader(HttpRequest? request)
    {
        string? header = request?.Headers.Authorization.ToString();
        if (string.IsNullOrWhiteSpace(header) ||
            !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string tokenText = header["Bearer ".Length..].Trim();
        if (string.IsNullOrWhiteSpace(tokenText))
            return null;

        try
        {
            var handler = new JwtSecurityTokenHandler();
            if (!handler.CanReadToken(tokenText))
                return null;

            JwtSecurityToken jwt = handler.ReadJwtToken(tokenText);
            foreach (string claimType in NameClaimTypes)
            {
                string? value = jwt.Claims.FirstOrDefault(c => c.Type == claimType)?.Value;
                if (!string.IsNullOrWhiteSpace(value))
                    return value.Trim();
            }
        }
        catch
        {
            // Malformed bearer header falls back to "service".
        }

        return null;
    }
}
