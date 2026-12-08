using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Finance.Api.Models;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Finance.Api.Tests;

public class ApiIntegrationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client;

    public ApiIntegrationTests(WebApplicationFactory<Program> factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task GetHealth_HealthEndpoint_Returns200WithVersion110()
    {
        var response = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Healthy", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal("BudgetFinance", doc.RootElement.GetProperty("service").GetString());
        Assert.Equal("1.1.0", doc.RootElement.GetProperty("version").GetString());
    }

    [Fact]
    public async Task GetHealth_ApiHealthEndpoint_Returns200WithVersion110()
    {
        var response = await _client.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Healthy", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal("BudgetFinance", doc.RootElement.GetProperty("service").GetString());
        Assert.Equal("1.1.0", doc.RootElement.GetProperty("version").GetString());
    }

    [Fact]
    public async Task GetBudgets_NewRoute_ReturnsAllDepartments()
    {
        var response = await _client.GetAsync("/api/budget/v1/budgets");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var budgets = await response.Content.ReadFromJsonAsync<List<Budget>>();
        Assert.NotNull(budgets);
        Assert.Equal(7, budgets.Count);
    }

    [Fact]
    public async Task GetBudgets_UnknownDepartment_Returns404InClassErrorFormat()
    {
        var response = await _client.GetAsync("/api/budget/v1/budgets/UNKNOWN_DEPT");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        var error = await response.Content.ReadFromJsonAsync<ApiError>();
        Assert.NotNull(error);
        Assert.Equal("not_found", error.Error);
        Assert.Contains("UNKNOWN_DEPT", error.Message);
        Assert.False(string.IsNullOrWhiteSpace(error.TraceId));
    }

    [Fact]
    public async Task GetAllocations_Emergency_ReturnsEMSAllocation()
    {
        var response = await _client.GetAsync("/api/budget/v1/allocations/emergency");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var allocation = await response.Content.ReadFromJsonAsync<DepartmentAllocation>();
        Assert.NotNull(allocation);
        Assert.Equal("EMS", allocation.DepartmentCode);
        Assert.Equal("Emergency Services", allocation.DepartmentName);
        Assert.Equal(4_500_000m, allocation.Allocated);
        Assert.Equal("CAD", allocation.Currency);
    }

    [Fact]
    public async Task GetAllocations_UnknownDepartment_Returns404InClassErrorFormat()
    {
        var response = await _client.GetAsync("/api/budget/v1/allocations/xyz");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        var error = await response.Content.ReadFromJsonAsync<ApiError>();
        Assert.NotNull(error);
        Assert.Equal("not_found", error.Error);
        Assert.Contains("xyz", error.Message);
        Assert.False(string.IsNullOrWhiteSpace(error.TraceId));
    }

    [Fact]
    public async Task PostExpenses_BrokenJson_Returns400InClassErrorFormat()
    {
        var content = new StringContent("{ broken json : true ", Encoding.UTF8, "application/json");
        var response = await _client.PostAsync("/api/budget/v1/expenses", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        var error = await response.Content.ReadFromJsonAsync<ApiError>();
        Assert.NotNull(error);
        Assert.Equal("bad_request", error.Error);
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
        Assert.False(string.IsNullOrWhiteSpace(error.TraceId));
    }
    // BF-23: Verify revenue validation uses the class error format.
    [Theory]
    [InlineData("DONATIONS", "SEC", 100, "Test", "Invalid revenue source.")]
    [InlineData("FINES", "", 100, "Test", "Department code is required.")]
    [InlineData("FINES", "SEC", 0, "Test", "Amount must be greater than zero.")]
    [InlineData("FINES", "SEC", 100.123, "Test", "Amount must have at most two decimal places.")]
    [InlineData("FINES", "SEC", 100, "", "Description is required.")]
    [InlineData("FINES", "XYZ", 100, "Test", "Unknown department code.")]
    public async Task PostRevenue_InvalidInput_Returns400InClassErrorFormat(
        string source,
        string departmentCode,
        double amount,
        string description,
        string expectedMessage)
    {
        var request = new
        {
            Source = source,
            DepartmentCode = departmentCode,
            Amount = (decimal)amount,
            Description = description
        };

        var response = await _client.PostAsJsonAsync(
            "/api/budget/v1/revenue", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        var error = await response.Content.ReadFromJsonAsync<ApiError>();

        Assert.NotNull(error);
        Assert.Equal("bad_request", error.Error);
        Assert.Equal(expectedMessage, error.Message);
        Assert.False(string.IsNullOrWhiteSpace(error.TraceId));
    }

    // BF-23: Malformed revenue requests must also use the class error format.
    [Fact]
    public async Task PostRevenue_BrokenJson_Returns400InClassErrorFormat()
    {
        var content = new StringContent(
            "{ broken json : true ",
            Encoding.UTF8,
            "application/json");

        var response = await _client.PostAsync(
            "/api/budget/v1/revenue", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        var error = await response.Content.ReadFromJsonAsync<ApiError>();

        Assert.NotNull(error);
        Assert.Equal("bad_request", error.Error);
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
        Assert.False(string.IsNullOrWhiteSpace(error.TraceId));
    }
    /// <summary>
    /// BF-20: Revenue list exposes fine details and notification
    /// status required by the revenue management frontend.
    /// </summary>
    [Fact]
    public async Task GetRevenue_FineRecord_ReturnsNoticeDetails()
    {
        var dueDate = DateTime.UtcNow
            .AddDays(-5)
            .ToString("yyyy-MM-dd");

        var request = new
        {
            source = "FINES",
            departmentCode = "SEC",
            amount = 150m,
            description = "BF-20 integration test fine",
            residentId = "RES-TEST-BF20",
            dueDate = dueDate
        };

        // Record an overdue fine.
        var createResponse = await _client.PostAsJsonAsync(
            "/api/budget/v1/revenue",
            request);

        Assert.Equal(
            HttpStatusCode.Created,
            createResponse.StatusCode);

        using var createdJson = JsonDocument.Parse(
            await createResponse.Content.ReadAsStringAsync());

        var fineId = createdJson.RootElement
            .GetProperty("revenue")
            .GetProperty("id")
            .GetGuid();

        // Retrieve the revenue list.
        var listResponse = await _client.GetAsync(
            "/api/budget/v1/revenue");

        Assert.Equal(
            HttpStatusCode.OK,
            listResponse.StatusCode);

        using var listJson = JsonDocument.Parse(
            await listResponse.Content.ReadAsStringAsync());

        Assert.Equal(
            JsonValueKind.Array,
            listJson.RootElement.ValueKind);

        var fine = Assert.Single(
            listJson.RootElement
                .EnumerateArray()
                .Where(item =>
                    item.GetProperty("id").GetGuid() == fineId));

        Assert.Equal(
            "FINES",
            fine.GetProperty("source").GetString());

        Assert.Equal(
            "SEC",
            fine.GetProperty("departmentCode").GetString());

        Assert.Equal(
            150m,
            fine.GetProperty("amount").GetDecimal());

        Assert.Equal(
            "RES-TEST-BF20",
            fine.GetProperty("residentId").GetString());

        Assert.Equal(
            dueDate,
            fine.GetProperty("dueDate").GetString());

        Assert.Equal(
            JsonValueKind.Null,
            fine.GetProperty("overdueNoticeStatus").ValueKind);
    }
}
