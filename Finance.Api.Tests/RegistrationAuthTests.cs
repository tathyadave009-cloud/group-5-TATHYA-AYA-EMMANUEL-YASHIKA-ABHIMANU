using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Finance.Api.Auth;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Finance.Api.Tests;

/// <summary>
/// BF-10: tokens are checked with Registration's POST /api/Login/validate (group 3),
/// because Registration does not share its signing key. Registration is faked here.
/// </summary>
public class RegistrationAuthTests
{
    /// <summary>Counts how many times our API asked Registration.</summary>
    private sealed class CallCounter
    {
        public int Calls;
    }

    /// <summary>Fake Registration validate endpoint with the same answers as the real one.</summary>
    private sealed class FakeRegistration : HttpMessageHandler
    {
        private readonly CallCounter _counter;
        private readonly bool _down;

        public FakeRegistration(CallCounter counter, bool down = false)
        {
            _counter = counter;
            _down = down;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _counter.Calls);

            if (_down)
                throw new HttpRequestException("Registration is down.");

            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/api/Login/validate", request.RequestUri!.AbsolutePath);

            string? token = request.Headers.Authorization?.Parameter;
            string? body = token switch
            {
                "manager-token" => """{"authenticated":true,"userId":"m-1","username":"financemanager","roles":["Manager"],"claims":[]}""",
                "user-token" => """{"authenticated":true,"userId":"u-1","username":"financeuser","roles":["User"],"claims":[]}""",
                _ => null
            };

            var response = body is null
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Content = new StringContent("""{"authenticated":false,"message":"Invalid JWT."}""", Encoding.UTF8, "application/json")
                }
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                };

            return Task.FromResult(response);
        }
    }

    private static WebApplicationFactory<Program> Api(CallCounter counter, bool registrationDown = false) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Registration:BaseUrl", "https://registration.test");
            builder.ConfigureTestServices(services =>
                services.AddHttpClient<RegistrationClient>()
                    .ConfigurePrimaryHttpMessageHandler(() => new FakeRegistration(counter, registrationDown)));
        });

    private static HttpRequestMessage PutBudget(string? token)
    {
        var message = new HttpRequestMessage(HttpMethod.Put, "/api/budget/v1/budgets/EMS")
        {
            Content = JsonContent.Create(new { allocated = 5_000_000m })
        };
        if (token != null)
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return message;
    }

    [Fact]
    public async Task ChangeBudget_NoToken_Returns401WithoutAskingRegistration()
    {
        var counter = new CallCounter();
        using var factory = Api(counter);

        var response = await factory.CreateClient().SendAsync(PutBudget(null));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("unauthorized", doc.RootElement.GetProperty("error").GetString());
        Assert.Equal(0, counter.Calls);
    }

    [Fact]
    public async Task ChangeBudget_ManagerFromRegistration_Returns200()
    {
        using var factory = Api(new CallCounter());

        var response = await factory.CreateClient().SendAsync(PutBudget("manager-token"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ChangeBudget_UserFromRegistration_Returns403InClassFormat()
    {
        using var factory = Api(new CallCounter());

        var response = await factory.CreateClient().SendAsync(PutBudget("user-token"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("forbidden", doc.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task ChangeBudget_TokenRegistrationRejects_Returns401()
    {
        using var factory = Api(new CallCounter());

        var response = await factory.CreateClient().SendAsync(PutBudget("made-up-token"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ChangeBudget_RegistrationDown_Returns401NotACrash()
    {
        using var factory = Api(new CallCounter(), registrationDown: true);

        var response = await factory.CreateClient().SendAsync(PutBudget("manager-token"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task SameToken_TwoRequests_AsksRegistrationOnce()
    {
        var counter = new CallCounter();
        using var factory = Api(counter);
        var client = factory.CreateClient();

        await client.SendAsync(PutBudget("manager-token"));
        await client.SendAsync(PutBudget("manager-token"));

        Assert.Equal(1, counter.Calls);
    }

    [Fact]
    public async Task PartnerCalls_NoToken_StillWorkWhenLoginIsOn()
    {
        // Transit, Emergency, HR and Maintenance call us without a user login.
        using var factory = Api(new CallCounter());
        var client = factory.CreateClient();

        var allocations = await client.GetAsync("/api/budget/v1/allocations/EMS");
        var expense = await client.PostAsJsonAsync("/api/budget/v1/expenses",
            new { departmentCode = "EMS", amount = 100m, description = "Partner test" });

        Assert.Equal(HttpStatusCode.OK, allocations.StatusCode);
        Assert.Equal(HttpStatusCode.Created, expense.StatusCode);
    }

    [Fact]
    public async Task PartnerCalls_RegistrationDown_StillWork()
    {
        // Even if Registration is down, reads from other services must keep working.
        using var factory = Api(new CallCounter(), registrationDown: true);
        var client = factory.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/budget/v1/allocations/EMS");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "manager-token");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
