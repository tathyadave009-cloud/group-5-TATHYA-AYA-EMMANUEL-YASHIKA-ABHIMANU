using Finance.Api.Controllers;
using Finance.Api.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Finance.Api.Tests;

/// <summary>BF-01 / BF-09: the health check reports the version and whether the database answers.</summary>
public class HealthTests
{
    /// <summary>A database factory that always fails, like an unreachable SQL Server.</summary>
    private sealed class BrokenDbFactory : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() =>
            throw new InvalidOperationException("Database is not reachable.");
    }

    [Fact]
    public async Task GetHealth_DatabaseAnswers_Returns200HealthyWithVersion110()
    {
        var controller = new HealthController(new TestDbFactory());

        var actionResult = await controller.GetHealth();
        var ok = Assert.IsType<OkObjectResult>(actionResult.Result);
        var health = Assert.IsType<HealthResponse>(ok.Value);

        Assert.Equal("Healthy", health.Status);
        Assert.Equal("BudgetFinance", health.Service);
        Assert.Equal("1.1.0", health.Version);
    }

    [Fact]
    public async Task GetHealth_DatabaseDown_Returns503Unhealthy()
    {
        var controller = new HealthController(new BrokenDbFactory());

        var actionResult = await controller.GetHealth();
        var result = Assert.IsType<ObjectResult>(actionResult.Result);
        var health = Assert.IsType<HealthResponse>(result.Value);

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, result.StatusCode);
        Assert.Equal("Unhealthy", health.Status);
        Assert.Equal("1.1.0", health.Version);
    }
}
