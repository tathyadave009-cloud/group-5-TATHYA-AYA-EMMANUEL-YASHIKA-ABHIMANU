using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Finance.Api.Services;

public sealed class HrClient
{
    private readonly HttpClient _httpClient;

    public HrClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<bool> TryNotifyDecisionAsync(
        string requisitionNumber,
        bool approved,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(requisitionNumber) ||
            _httpClient.BaseAddress is null)
        {
            return false;
        }

        string number = Uri.EscapeDataString(requisitionNumber.Trim());
        string decision = approved ? "Approved" : "Rejected";

        using var timeout = CancellationTokenSource
            .CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));

        using var request = new HttpRequestMessage(
            HttpMethod.Patch,
            $"requisitions/{number}")
        {
            Content = JsonContent.Create(new { budgetDecision = decision })
        };

        try
        {
            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);

            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }
    /// <summary>
    /// BF-30 (HR-C19): headcount and salary totals per department from HR with
    /// GET {Hr:BaseUrl}/headcounts/payroll. HR only shares totals, never individual salaries.
    /// The base URL is HR's API root; the path is not under /api/hr/v1 (HR's OpenAPI, /openapi/v1.json).
    /// </summary>
    /// <param name="cancellationToken">Cancels the call; a 5 second timeout also applies.</param>
    /// <returns>
    /// HR's PayrollHeadcountDto as sent: { asOf, departments: [{ code, name, headcount, fullTime, partTime,
    /// totalAnnualSalary, averageAnnualSalary, missingCompensation }], totalHeadcount, totalAnnualSalary }.
    /// Null when HR is not configured, down, slow, or answers with anything that is not that object
    /// (for example HR's web page), so the page never shows made-up totals.
    /// </returns>
    public async Task<JsonElement?> TryGetPayrollAsync(CancellationToken cancellationToken = default)
    {
        if (_httpClient.BaseAddress is null)
            return null;

        using var timeout = CancellationTokenSource
            .CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));

        try
        {
            using var response = await _httpClient.GetAsync("headcounts/payroll", timeout.Token);
            if (!response.IsSuccessStatusCode)
                return null;

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);

            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("departments", out var departments) ||
                departments.ValueKind != JsonValueKind.Array)
                return null;

            return root.Clone();
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}
