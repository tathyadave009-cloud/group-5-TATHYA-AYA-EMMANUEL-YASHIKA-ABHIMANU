using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Finance.Api.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

// BF-29: the whole HTTP path through our API, with HR replaced by a fake handler:
// HR posts a funding request with requisitionNumber, role and positions as their own fields,
// a manager decides it, and our API sends PATCH {Hr:BaseUrl}/requisitions/{number}.
public class HrDecisionEndToEndTests
{
    private const string Route = "/api/budget/v1/funding-requests";

    private static WebApplicationFactory<Program> Api(FundingRequestHrNotificationTests.FakeHrHandler hr) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Hr:BaseUrl", "https://hr.example.test");
            builder.ConfigureTestServices(services =>
                services.AddHttpClient<HrClient>()
                    .ConfigurePrimaryHttpMessageHandler(() => hr));
        });

    [Theory]
    [InlineData(true, "Approved")]
    [InlineData(false, "Rejected")]
    public async Task HrRequest_Decided_PatchesHrRequisitionAndShowsNotified(bool approved, string decision)
    {
        var hr = new FundingRequestHrNotificationTests.FakeHrHandler(
            HttpStatusCode.OK,
            FundingRequestHrNotificationTests.RequisitionJson("REQ-0000042", decision),
            "application/json");
        using var factory = Api(hr);
        using var client = factory.CreateClient();

        // The reason deliberately holds a different number: it must not be used.
        using var created = await client.PostAsJsonAsync(Route, new
        {
            departmentCode = "EMS",
            amount = 65000m,
            reason = "Hire requisition REQ-9999999 (text only)",
            urgent = true,
            requisitionNumber = "REQ-0000042",
            role = "Primary Care Paramedic",
            positions = 2
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var createdJson = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var request = createdJson.RootElement;
        Assert.Equal("REQ-0000042", request.GetProperty("requisitionNumber").GetString());
        Assert.Equal("Primary Care Paramedic", request.GetProperty("role").GetString());
        Assert.Equal(2, request.GetProperty("positions").GetInt32());
        var id = request.GetProperty("id").GetGuid();

        using var decided = await client.PutAsJsonAsync($"{Route}/{id}/decision", new { approved });
        Assert.Equal(HttpStatusCode.OK, decided.StatusCode);

        Assert.Equal(1, hr.CallCount);
        Assert.Equal(HttpMethod.Patch, hr.Method);
        Assert.Equal("/requisitions/REQ-0000042", hr.Path);
        using (var body = JsonDocument.Parse(hr.Body))
            Assert.Equal(decision, body.RootElement.GetProperty("budgetDecision").GetString());

        using var fetched = await client.GetAsync($"{Route}/{id}");
        using var fetchedJson = JsonDocument.Parse(await fetched.Content.ReadAsStringAsync());
        Assert.True(fetchedJson.RootElement.GetProperty("hrNotified").GetBoolean());
    }

    [Fact]
    public async Task HrDown_DecisionIsKept_AndHrNotifiedIsFalse()
    {
        var hr = new FundingRequestHrNotificationTests.FakeHrHandler(
            HttpStatusCode.ServiceUnavailable, "{}", "application/json");
        using var factory = Api(hr);
        using var client = factory.CreateClient();

        using var created = await client.PostAsJsonAsync(Route, new
        {
            departmentCode = "EMS",
            amount = 1000m,
            reason = "HR down test",
            urgent = false,
            requisitionNumber = "REQ-0000043",
            role = "Dispatcher",
            positions = 1
        });
        using var createdJson = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var id = createdJson.RootElement.GetProperty("id").GetGuid();

        using var decided = await client.PutAsJsonAsync($"{Route}/{id}/decision", new { approved = true });
        Assert.Equal(HttpStatusCode.OK, decided.StatusCode);

        using var decidedJson = JsonDocument.Parse(await decided.Content.ReadAsStringAsync());
        Assert.Equal((int)FundingRequestStatus.Approved, decidedJson.RootElement.GetProperty("status").GetInt32());
        Assert.False(decidedJson.RootElement.GetProperty("hrNotified").GetBoolean());
        Assert.Equal(1, hr.CallCount);
    }
}
