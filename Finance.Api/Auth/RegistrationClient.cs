using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Finance.Api.Auth;

/// <summary>
/// BF-10: what Registration (group 3) answers when we ask it to check a user's token.
/// </summary>
/// <param name="Authenticated">True when Registration accepts the token.</param>
/// <param name="UserId">Registration's user id.</param>
/// <param name="Username">The username, for example <c>financemanager</c>.</param>
/// <param name="Roles">Registration roles, for example <c>Manager</c> or <c>User</c>.</param>
public sealed record RegistrationValidation(
    [property: JsonPropertyName("authenticated")] bool Authenticated,
    [property: JsonPropertyName("userId")] string? UserId,
    [property: JsonPropertyName("username")] string? Username,
    [property: JsonPropertyName("roles")] IReadOnlyList<string>? Roles);

/// <summary>
/// BF-10: typed HTTP client for Registration's token check,
/// <c>POST {Registration:BaseUrl}/api/Login/validate</c> with the user's token as a Bearer header.
/// Registration does not share its signing key, so every service checks tokens this way.
/// </summary>
public sealed class RegistrationClient
{
    /// <summary>How long we wait for Registration before giving up.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    private readonly HttpClient _httpClient;

    /// <summary>Creates the client around the HttpClient configured in <see cref="AuthSetup"/>.</summary>
    /// <param name="httpClient">HttpClient whose BaseAddress is Registration's API root.</param>
    public RegistrationClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    /// <summary>
    /// Asks Registration whether a token is valid.
    /// </summary>
    /// <param name="token">The raw JWT from the Authorization header.</param>
    /// <param name="cancellationToken">Cancels the call; a 3 second timeout also applies.</param>
    /// <returns>
    /// Registration's answer (with <c>Authenticated = false</c> when it rejects the token),
    /// or null when Registration is down, slow or answers with something unexpected.
    /// </returns>
    public async Task<RegistrationValidation?> ValidateAsync(string token, CancellationToken cancellationToken = default)
    {
        if (_httpClient.BaseAddress is null || string.IsNullOrWhiteSpace(token))
            return null;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/Login/validate");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var response = await _httpClient.SendAsync(request, timeout.Token);

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new RegistrationValidation(false, null, null, Array.Empty<string>());

            if (!response.IsSuccessStatusCode)
                return null;

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            return await JsonSerializer.DeserializeAsync<RegistrationValidation>(stream, cancellationToken: timeout.Token);
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}
