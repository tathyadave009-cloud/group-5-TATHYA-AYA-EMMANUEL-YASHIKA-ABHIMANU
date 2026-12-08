using System.Net;
using System.Text;
using System.Text.Json;
using Finance.Api.Controllers;
using Finance.Api.Models;
using Finance.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Finance.Api.Tests;

// BF-30: GET /api/budget/v1/hr/payroll reads HR's /headcounts/payroll.
public class HrPayrollTests
{
    // Same shape as HR's live GET /headcounts/payroll (PayrollHeadcountDto in HR's OpenAPI).
    private const string HrPayrollJson =
        "{\"asOf\":\"2026-12-08\",\"departments\":[" +
        "{\"code\":\"EMS\",\"name\":\"Emergency Services\",\"headcount\":8,\"fullTime\":7,\"partTime\":1," +
        "\"totalAnnualSalary\":599000.00,\"averageAnnualSalary\":74875.00,\"missingCompensation\":0}," +
        "{\"code\":\"BUD\",\"name\":\"Budget & Treasury\",\"headcount\":2,\"fullTime\":2,\"partTime\":0," +
        "\"totalAnnualSalary\":95000.00,\"averageAnnualSalary\":47500.00,\"missingCompensation\":0}]," +
        "\"totalHeadcount\":10,\"totalAnnualSalary\":694000.00}";

    [Fact]
    public async Task Payroll_HrSendsJsonThatIsNotPayroll_Returns503()
    {
        // e.g. the base URL points at the wrong HR endpoint, or HR sends a bare list.
        var handler = new PayrollHandler(HttpStatusCode.OK, "[{\"code\":\"EMS\"}]");

        var result = await Controller(handler).GetPayrollAsync(CancellationToken.None);

        var obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(503, obj.StatusCode);
    }

    private sealed class PayrollHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly string _body;
        public string? Path { get; private set; }
        public HttpMethod? Method { get; private set; }

        public PayrollHandler(HttpStatusCode status, string body)
        {
            _status = status;
            _body = body;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Path = request.RequestUri?.AbsolutePath;
            Method = request.Method;
            return Task.FromResult(new HttpResponseMessage(_status)
            {
                Content = new StringContent(_body, Encoding.UTF8, "application/json")
            });
        }
    }

    private static HrController Controller(HttpMessageHandler handler, bool configured = true)
    {
        var http = new HttpClient(handler);
        if (configured)
            http.BaseAddress = new Uri("https://hr.example.test/");
        return new HrController(new HrClient(http));
    }

    [Fact]
    public async Task Payroll_HrAnswers_Returns200WithHrTotals()
    {
        var handler = new PayrollHandler(HttpStatusCode.OK, HrPayrollJson);

        var result = await Controller(handler).GetPayrollAsync(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var json = Assert.IsType<JsonElement>(ok.Value);
        Assert.Equal(JsonValueKind.Object, json.ValueKind);
        var ems = json.GetProperty("departments")[0];
        Assert.Equal("EMS", ems.GetProperty("code").GetString());
        Assert.Equal(8, ems.GetProperty("headcount").GetInt32());
        Assert.Equal(599000m, ems.GetProperty("totalAnnualSalary").GetDecimal());
        Assert.Equal(10, json.GetProperty("totalHeadcount").GetInt32());
        Assert.Equal(694000m, json.GetProperty("totalAnnualSalary").GetDecimal());
        Assert.Equal(HttpMethod.Get, handler.Method);
        Assert.Equal("/headcounts/payroll", handler.Path);
    }

    [Fact]
    public async Task Payroll_HrDown_Returns503InClassFormat()
    {
        var handler = new PayrollHandler(HttpStatusCode.InternalServerError, "{}");

        var result = await Controller(handler).GetPayrollAsync(CancellationToken.None);

        var obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(503, obj.StatusCode);
        var error = Assert.IsType<ApiError>(obj.Value);
        Assert.Equal("service_unavailable", error.Error);
    }

    [Fact]
    public async Task Payroll_HrNotConfigured_Returns503WithoutCallingHr()
    {
        var handler = new PayrollHandler(HttpStatusCode.OK, "[]");

        var result = await Controller(handler, configured: false).GetPayrollAsync(CancellationToken.None);

        var obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(503, obj.StatusCode);
        Assert.Null(handler.Method);
    }

    [Fact]
    public async Task Payroll_HrSendsNotJson_Returns503()
    {
        var handler = new PayrollHandler(HttpStatusCode.OK, "<html>not json</html>");

        var result = await Controller(handler).GetPayrollAsync(CancellationToken.None);

        var obj = Assert.IsType<ObjectResult>(result);
        Assert.Equal(503, obj.StatusCode);
    }
}
