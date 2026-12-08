using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;
using Finance.Api.Services;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Finance.Api.Tests;

/// <summary>
/// Verifies the standard BF-23 API error response format.
/// </summary>
public class BF23ErrorIntegrationTests
    : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client;

    private const string FundingRoute =
        "/api/budget/v1/funding-requests";

    private const string RevenueRoute =
        "/api/budget/v1/revenue";

    public BF23ErrorIntegrationTests(
        WebApplicationFactory<Program> factory)
    {
        _client = factory.CreateClient();
    }

    private static async Task AssertErrorAsync(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus,
        string expectedError)
    {
        Assert.Equal(expectedStatus, response.StatusCode);

        Assert.Equal(
            "application/json",
            response.Content.Headers.ContentType?.MediaType);

        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());

        var body = document.RootElement;

        Assert.Equal(
            expectedError,
            body.GetProperty("error").GetString());

        Assert.False(string.IsNullOrWhiteSpace(
            body.GetProperty("message").GetString()));

        Assert.False(string.IsNullOrWhiteSpace(
            body.GetProperty("traceId").GetString()));
    }

    /// <summary>
    /// Verifies invalid funding requests return standard HTTP 400.
    /// </summary>
    [Fact]
    public async Task Funding_InvalidAmount_ReturnsStandard400()
    {
        var response = await _client.PostAsJsonAsync(
            FundingRoute,
            new
            {
                departmentCode = "EMS",
                amount = -100m,
                reason = "BF-23 invalid funding test",
                urgent = false
            });

        await AssertErrorAsync(
            response,
            HttpStatusCode.BadRequest,
            "bad_request");
    }

    /// <summary>
    /// Verifies unknown funding requests return standard HTTP 404.
    /// </summary>
    [Fact]
    public async Task Funding_UnknownId_ReturnsStandard404()
    {
        var response = await _client.GetAsync(
            $"{FundingRoute}/{Guid.NewGuid()}");

        await AssertErrorAsync(
            response,
            HttpStatusCode.NotFound,
            "not_found");
    }

    /// <summary>
    /// Verifies decisions on unknown requests return standard HTTP 404.
    /// </summary>
    [Fact]
    public async Task Funding_UnknownDecision_ReturnsStandard404()
    {
        var response = await _client.PutAsJsonAsync(
            $"{FundingRoute}/{Guid.NewGuid()}/decision",
            new { approved = false });

        await AssertErrorAsync(
            response,
            HttpStatusCode.NotFound,
            "not_found");
    }

    /// <summary>
    /// Verifies repeated funding decisions return standard HTTP 409.
    /// </summary>
    [Fact]
    public async Task Funding_RepeatedDecision_ReturnsStandard409()
    {
        var created = await _client.PostAsJsonAsync(
            FundingRoute,
            new
            {
                departmentCode = "EMS",
                amount = 100m,
                reason = "BF-23 conflict test",
                urgent = false
            });

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var document = JsonDocument.Parse(
            await created.Content.ReadAsStringAsync());

        var id = document.RootElement
            .GetProperty("id").GetGuid();

        var first = await _client.PutAsJsonAsync(
            $"{FundingRoute}/{id}/decision",
            new { approved = false });

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        var second = await _client.PutAsJsonAsync(
            $"{FundingRoute}/{id}/decision",
            new { approved = true });

        await AssertErrorAsync(
            second,
            HttpStatusCode.Conflict,
            "conflict");
    }

    /// <summary>
    /// Verifies unknown revenue notices return standard HTTP 404.
    /// </summary>
    [Fact]
    public async Task Revenue_UnknownNotice_ReturnsStandard404()
    {
        var response = await _client.PostAsync(
            $"{RevenueRoute}/{Guid.NewGuid()}/overdue-notice",
            null);

        await AssertErrorAsync(
            response,
            HttpStatusCode.NotFound,
            "not_found");
    }

    /// <summary>
    /// Verifies invalid overdue notices return standard HTTP 400.
    /// </summary>
    [Theory]
    [InlineData("FEES")]
    [InlineData("FINES")]
    public async Task Revenue_InvalidNotice_ReturnsStandard400(
        string source)
    {
        var created = await _client.PostAsJsonAsync(
            RevenueRoute,
            new
            {
                source,
                departmentCode = "SEC",
                amount = 100m,
                description = "BF-23 notice validation test"
            });

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var document = JsonDocument.Parse(
            await created.Content.ReadAsStringAsync());

        var id = document.RootElement
            .GetProperty("revenue")
            .GetProperty("id").GetGuid();

        var response = await _client.PostAsync(
            $"{RevenueRoute}/{id}/overdue-notice",
            null);

        await AssertErrorAsync(
            response,
            HttpStatusCode.BadRequest,
            "bad_request");
    }

    /// <summary>
    /// Verifies a fine that is not overdue returns standard HTTP 400.
    /// </summary>
    [Fact]
    public async Task Revenue_FineNotOverdue_ReturnsStandard400()
    {
        var created = await _client.PostAsJsonAsync(
            RevenueRoute,
            new
            {
                source = "FINES",
                departmentCode = "SEC",
                amount = 100m,
                description = "BF-23 future fine test",
                residentId = "RES-TEST-001",
                dueDate = DateTime.UtcNow.AddDays(5)
                    .ToString("yyyy-MM-dd")
            });

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var document = JsonDocument.Parse(
            await created.Content.ReadAsStringAsync());

        var id = document.RootElement
            .GetProperty("revenue")
            .GetProperty("id").GetGuid();

        var response = await _client.PostAsync(
            $"{RevenueRoute}/{id}/overdue-notice",
            null);

        await AssertErrorAsync(
            response,
            HttpStatusCode.BadRequest,
            "bad_request");
    }

    /// <summary>
    /// Simulates a successful response from Security.
    /// </summary>
    private sealed class SuccessfulSecurityHandler
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    /// <summary>
    /// Verifies duplicate overdue notices return standard HTTP 409.
    /// </summary>
    [Fact]
    public async Task Revenue_RepeatedNotice_ReturnsStandard409()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureTestServices(services =>
                {
                    services.AddTransient<SecurityNotificationService>(
                        _ =>
                        {
                            var configuration =
                                new ConfigurationBuilder()
                                    .AddInMemoryCollection(
                                        new Dictionary<string, string?>
                                        {
                                            ["Security:BaseUrl"] =
                                                "http://security.test",
                                            ["Security:OverdueNoticePath"] =
                                                "/overdue-notice"
                                        })
                                    .Build();

                            return new SecurityNotificationService(
                                new HttpClient(
                                    new SuccessfulSecurityHandler()),
                                configuration,
                                NullLogger<SecurityNotificationService>
                                    .Instance);
                        });
                });
            });

        using var client = factory.CreateClient();

        var created = await client.PostAsJsonAsync(
            RevenueRoute,
            new
            {
                source = "FINES",
                departmentCode = "SEC",
                amount = 150m,
                description = "BF-23 duplicate notice test",
                residentId = "RES-TEST-002",
                dueDate = DateTime.UtcNow.AddDays(-5)
                    .ToString("yyyy-MM-dd")
            });

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var document = JsonDocument.Parse(
            await created.Content.ReadAsStringAsync());

        var id = document.RootElement
            .GetProperty("revenue")
            .GetProperty("id").GetGuid();

        var first = await client.PostAsync(
            $"{RevenueRoute}/{id}/overdue-notice",
            null);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        using var firstBody = JsonDocument.Parse(
            await first.Content.ReadAsStringAsync());

        Assert.Equal(
            "Sent",
            firstBody.RootElement
                .GetProperty("status").GetString());

        var second = await client.PostAsync(
            $"{RevenueRoute}/{id}/overdue-notice",
            null);

        await AssertErrorAsync(
            second,
            HttpStatusCode.Conflict,
            "conflict");
    }
}