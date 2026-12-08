using Finance.Api.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Finance.Api.Controllers;

/// <summary>
/// Answer of the health check.
/// </summary>
/// <param name="Status"><c>Healthy</c>, or <c>Unhealthy</c> when the database can't be reached.</param>
/// <param name="Service">Always <c>BudgetFinance</c>.</param>
/// <param name="Version">The release version of the API.</param>
public record HealthResponse(
    string Status,
    string Service,
    string Version);

/// <summary>
/// BF-01 / BF-09: health check used by Azure, the other teams and our tests.
/// It also checks that the database answers, so a broken database shows up as 503.
/// </summary>
[ApiController]
public class HealthController : ControllerBase
{
    /// <summary>The release version of the API (final release).</summary>
    public const string Version = "1.1.0";

    private readonly IDbContextFactory<AppDbContext> _dbFactory;

    /// <summary>Creates the controller.</summary>
    /// <param name="dbFactory">Factory for the Finance database.</param>
    public HealthController(IDbContextFactory<AppDbContext> dbFactory)
    {
        _dbFactory = dbFactory;
    }

    /// <summary>
    /// Returns 200 Healthy when the database answers, or 503 Unhealthy when it doesn't.
    /// </summary>
    /// <param name="cancellationToken">Cancels the check when the caller leaves.</param>
    [HttpGet("health")]
    [HttpGet("api/health")]
    [ProducesResponseType(typeof(HealthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(HealthResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<HealthResponse>> GetHealth(CancellationToken cancellationToken = default)
    {
        bool databaseOk;
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            databaseOk = await db.Database.CanConnectAsync(cancellationToken);
        }
        catch (Exception)
        {
            databaseOk = false;
        }

        if (!databaseOk)
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new HealthResponse("Unhealthy", "BudgetFinance", Version));

        return Ok(new HealthResponse("Healthy", "BudgetFinance", Version));
    }
}
