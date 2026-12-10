using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Finance.Api.Controllers;
using Finance.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Xunit;

// BF-29: the funding decision goes back to HR with PATCH {Hr:BaseUrl}/requisitions/{number}
// and { "budgetDecision": d, "status": d } (HR's OpenAPI, UpdateRequisitionRequest), or the decision alone if HR refuses the move.
// HR answers 200 with the updated RequisitionDto.
public class FundingRequestHrNotificationTests
{
    private const string HrRoot = "https://hr.example.test/";

    /// <summary>A trimmed RequisitionDto as HR's PATCH returns it.</summary>
    internal static string RequisitionJson(string number, string budgetDecision) =>
        "{\"requisitionNumber\":\"" + number + "\",\"type\":\"Hire\"," +
        "\"department\":{\"code\":\"EMS\",\"name\":\"Emergency Services\"}," +
        "\"roleTitle\":\"Paramedic\",\"positions\":1,\"positionsFilled\":0," +
        "\"status\":\"AwaitingBudget\",\"reasonCode\":\"VACANCY\"," +
        "\"budgetDecision\":\"" + budgetDecision + "\",\"staffNumber\":null," +
        "\"createdAtUtc\":\"2026-12-01T10:00:00Z\",\"funding\":null}";

    [Theory]
    [InlineData(true, 200, "Approved", true)]
    [InlineData(false, 200, "Rejected", true)]
    [InlineData(true, 503, "Approved", false)]
    [InlineData(false, 503, "Rejected", false)]
    public async Task DecisionIsKeptWhetherHrNotificationSucceedsOrFails(
        bool approved,
        int hrStatusCode,
        string expectedDecision,
        bool expectedNotified)
    {
        string body = hrStatusCode == 200
            ? RequisitionJson("REQ-0000001", expectedDecision)
            : "{\"title\":\"Service Unavailable\",\"status\":503}";

        using var handler = new FakeHrHandler((HttpStatusCode)hrStatusCode, body, "application/json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri(HrRoot) };

        var service = new FundingRequestService(new FakeBudgetFundingService());
        var controller = new FundingRequestsController(service);

        var created = service.Create(
            "EMS", 100m, "Sprint 3 HR notification test", false,
            "REQ-0000001", "Paramedic", 1);

        var result = await controller.DecideAsync(
            created.Id,
            new FundingDecisionRequest(approved),
            new HrClient(httpClient),
            CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var returned = Assert.IsType<FundingRequest>(ok.Value);
        var saved = Assert.Single(service.GetAll());

        var expectedStatus = approved
            ? FundingRequestStatus.Approved
            : FundingRequestStatus.Rejected;

        Assert.Equal(expectedStatus, returned.Status);
        Assert.Equal(expectedStatus, saved.Status);
        Assert.NotNull(saved.DecidedAtUtc);
        Assert.Equal<bool?>(expectedNotified, returned.HrNotified);
        Assert.Equal<bool?>(expectedNotified, saved.HrNotified);

        Assert.Equal(1, handler.CallCount);
        Assert.Equal(HttpMethod.Patch, handler.Method);
        Assert.Equal("/requisitions/REQ-0000001", handler.Path);

        using var payload = JsonDocument.Parse(handler.Body);
        Assert.Equal(
            expectedDecision,
            payload.RootElement.GetProperty("budgetDecision").GetString());
        // The same call also moves HR's requisition on (AwaitingBudget -> Approved / Rejected).
        Assert.Equal(
            expectedDecision,
            payload.RootElement.GetProperty("status").GetString());
    }

    [Theory]
    [InlineData(400)]
    [InlineData(422)]
    public async Task TryNotifyDecision_HrRefusesStatusMove_SendsDecisionAlone(int refusal)
    {
        // HR refuses the status move (for example the requisition is already Filling),
        // so we send the budget decision alone and HR still records it.
        using var handler = new SequenceHrHandler(
            ((HttpStatusCode)refusal, "{\"title\":\"Not an allowed move\"}"),
            (HttpStatusCode.OK, RequisitionJson("REQ-0000001", "Approved")));
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri(HrRoot) };

        bool notified = await new HrClient(httpClient)
            .TryNotifyDecisionAsync("REQ-0000001", approved: true);

        Assert.True(notified);
        Assert.Equal(2, handler.Bodies.Count);

        using (var first = JsonDocument.Parse(handler.Bodies[0]))
        {
            Assert.Equal("Approved", first.RootElement.GetProperty("budgetDecision").GetString());
            Assert.Equal("Approved", first.RootElement.GetProperty("status").GetString());
        }

        using (var second = JsonDocument.Parse(handler.Bodies[1]))
        {
            Assert.Equal("Approved", second.RootElement.GetProperty("budgetDecision").GetString());
            Assert.Single(second.RootElement.EnumerateObject());
        }
    }

    [Fact]
    public async Task TryNotifyDecision_HrDown_DoesNotRetryWithoutStatus()
    {
        using var handler = new SequenceHrHandler(
            (HttpStatusCode.ServiceUnavailable, "{}"));
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri(HrRoot) };

        bool notified = await new HrClient(httpClient)
            .TryNotifyDecisionAsync("REQ-0000001", approved: false);

        Assert.False(notified);
        Assert.Single(handler.Bodies);
    }

    [Fact]
    public async Task TryNotifyDecision_HrSendsWebPageWith200_ReturnsFalse()
    {
        // HR's host answers unknown paths (such as /api/hr/v1/...) with its website and 200.
        using var handler = new FakeHrHandler(
            HttpStatusCode.OK, "<!doctype html><html><body>CMES</body></html>", "text/html");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri(HrRoot) };

        bool notified = await new HrClient(httpClient)
            .TryNotifyDecisionAsync("REQ-0000001", approved: true);

        Assert.False(notified);
    }

    [Fact]
    public async Task TryNotifyDecision_HrRecordsDifferentDecision_ReturnsFalse()
    {
        using var handler = new FakeHrHandler(
            HttpStatusCode.OK, RequisitionJson("REQ-0000001", "Pending"), "application/json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri(HrRoot) };

        bool notified = await new HrClient(httpClient)
            .TryNotifyDecisionAsync("REQ-0000001", approved: true);

        Assert.False(notified);
    }

    [Fact]
    public async Task TryNotifyDecision_HrNotConfigured_DoesNotCall()
    {
        using var handler = new FakeHrHandler(HttpStatusCode.OK, "{}", "application/json");
        using var httpClient = new HttpClient(handler); // no BaseAddress

        bool notified = await new HrClient(httpClient)
            .TryNotifyDecisionAsync("REQ-0000001", approved: true);

        Assert.False(notified);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task TryNotifyDecision_RequisitionNumberIsEscapedInPath()
    {
        using var handler = new FakeHrHandler(
            HttpStatusCode.OK, RequisitionJson("REQ 1/2", "Rejected"), "application/json");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri(HrRoot) };

        bool notified = await new HrClient(httpClient)
            .TryNotifyDecisionAsync(" REQ 1/2 ", approved: false);

        Assert.True(notified);
        Assert.Equal("/requisitions/REQ%201%2F2", handler.RawPath);
    }

    private sealed class FakeBudgetFundingService : IBudgetFundingService
    {
        public void AddFunds(string departmentCode, decimal amount) { }
    }

    /// <summary>Fake HR service that answers each call with the next response in its list.</summary>
    private sealed class SequenceHrHandler : HttpMessageHandler
    {
        private readonly (HttpStatusCode Status, string Body)[] _responses;

        public SequenceHrHandler(params (HttpStatusCode Status, string Body)[] responses)
        {
            _responses = responses;
        }

        public System.Collections.Generic.List<string> Bodies { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            var (status, body) = _responses[Math.Min(Bodies.Count - 1, _responses.Length - 1)];
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        }
    }

    /// <summary>Fake HR service that records the outbound request.</summary>
    internal sealed class FakeHrHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _statusCode;
        private readonly string _responseBody;
        private readonly string _mediaType;

        public FakeHrHandler(HttpStatusCode statusCode, string responseBody, string mediaType)
        {
            _statusCode = statusCode;
            _responseBody = responseBody;
            _mediaType = mediaType;
        }

        public int CallCount { get; private set; }
        public HttpMethod? Method { get; private set; }
        public string? Path { get; private set; }
        public string? RawPath { get; private set; }
        public string Body { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            Method = request.Method;
            Path = request.RequestUri?.AbsolutePath;
            RawPath = request.RequestUri?.GetComponents(UriComponents.Path, UriFormat.UriEscaped) is { } p
                ? "/" + p
                : null;
            Body = request.Content is null
                ? ""
                : await request.Content.ReadAsStringAsync(cancellationToken);

            return new HttpResponseMessage(_statusCode)
            {
                Content = new StringContent(_responseBody, Encoding.UTF8, _mediaType)
            };
        }
    }
}
