using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Finance.Api.Auth;

/// <summary>
/// BF-10: signs a request in from the Bearer token by asking Registration's validate endpoint.
/// The answer is cached for a short time so one page load does not call Registration many times.
/// No token means "not logged in"; only Manager actions require a login, so other services keep working.
/// </summary>
public sealed class RegistrationAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    /// <summary>Name of this authentication scheme.</summary>
    public const string SchemeName = "Registration";

    /// <summary>How long a valid answer from Registration is reused.</summary>
    public static readonly TimeSpan ValidCacheTime = TimeSpan.FromMinutes(2);

    /// <summary>How long a rejected or failed check is reused, so a bad token does not flood Registration.</summary>
    public static readonly TimeSpan FailedCacheTime = TimeSpan.FromSeconds(30);

    private readonly RegistrationClient _registration;
    private readonly IMemoryCache _cache;

    /// <summary>Creates the handler (called by ASP.NET Core for every request).</summary>
    public RegistrationAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        RegistrationClient registration,
        IMemoryCache cache)
        : base(options, logger, encoder)
    {
        _registration = registration;
        _cache = cache;
    }

    /// <summary>Reads the Bearer token and turns Registration's answer into a signed-in user with roles.</summary>
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? header = Request.Headers.Authorization;
        if (string.IsNullOrWhiteSpace(header) ||
            !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return AuthenticateResult.NoResult();

        string token = header["Bearer ".Length..].Trim();
        if (token.Length == 0)
            return AuthenticateResult.NoResult();

        string cacheKey = "registration:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

        if (!_cache.TryGetValue(cacheKey, out RegistrationValidation? result))
        {
            result = await _registration.ValidateAsync(token, Context.RequestAborted);
            _cache.Set(cacheKey, result, result?.Authenticated == true ? ValidCacheTime : FailedCacheTime);
        }

        if (result is null)
        {
            Logger.LogWarning("Security: Registration could not be reached to check a token.");
            return AuthenticateResult.Fail("Registration is not reachable right now.");
        }

        if (!result.Authenticated || string.IsNullOrWhiteSpace(result.Username))
            return AuthenticateResult.Fail("Registration rejected the token.");

        var claims = new List<Claim> { new(ClaimTypes.Name, result.Username) };
        if (!string.IsNullOrWhiteSpace(result.UserId))
            claims.Add(new Claim(ClaimTypes.NameIdentifier, result.UserId));
        foreach (string role in result.Roles ?? Array.Empty<string>())
            claims.Add(new Claim(ClaimTypes.Role, role));

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        return AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName));
    }
}
