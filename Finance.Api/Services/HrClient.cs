using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Finance.Api.Services;

/// <summary>
/// Typed HTTP client for the Staff/HR service (group 6).
/// The base address comes from the <c>Hr:BaseUrl</c> setting and must be the root of HR's API
/// (e.g. https://cmes-staffhr-api-gtofz7g3n2z56.azurewebsites.net/), because HR's routes
/// (/requisitions, /headcounts/payroll) are not under /api/hr/v1. Contract source: HR's OpenAPI
/// document at {Hr:BaseUrl}/openapi/v1.json.
/// </summary>
public sealed class HrClient
{
    private readonly HttpClient _httpClient;

    /// <summary>Creates the client around the HttpClient configured in Program.cs.</summary>
    /// <param name="httpClient">HttpClient whose BaseAddress is HR's API root, or null when HR is not configured.</param>
    public HrClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    /// <summary>
    /// BF-29 (HR-C17): tells HR the budget decision for a hire requisition with
    /// PATCH {Hr:BaseUrl}/requisitions/{number} and body { "budgetDecision": "Approved" | "Rejected" }.
    /// </summary>
    /// <param name="requisitionNumber">HR's requisition number, e.g. REQ-0000001 (sent by HR as its own field).</param>
    /// <param name="approved">True for Approved, false for Rejected.</param>
    /// <param name="cancellationToken">Cancels the call; a 5 second timeout also applies.</param>
    /// <returns>
    /// True only when HR answers 2xx with its requisition (JSON) showing the same budgetDecision.
    /// False when HR is not configured, down, slow, refuses the change, or answers with something
    /// that is not the requisition (for example a web page), so the page shows "Failed" instead of a false "Yes".
    /// </returns>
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

            if (!response.IsSuccessStatusCode)
                return false;

            // HR answers 200 with the updated RequisitionDto. Check it really is HR's
            // requisition and that it now carries our decision.
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);

            return document.RootElement.ValueKind == JsonValueKind.Object &&
                   document.RootElement.TryGetProperty("budgetDecision", out var recorded) &&
                   recorded.ValueKind == JsonValueKind.String &&
                   string.Equals(recorded.GetString(), decision, StringComparison.OrdinalIgnoreCase);
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (JsonException)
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
