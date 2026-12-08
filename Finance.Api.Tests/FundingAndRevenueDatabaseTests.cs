using System.Net;
using System.Net.Http.Json;
using Finance.Api.Data;
using Finance.Api.Models;
using Finance.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Finance.Api.Tests;

/// <summary>
/// BF-09 and #52 tests verifying database persistence of funding requests and revenue,
/// EF Core SQL Server migration discovery, and resilient startup error handling.
/// </summary>
public class FundingAndRevenueDatabaseTests
{
    [Fact]
    public void ApprovedFundingRequest_SurvivesNewDbContextAndServiceRestart()
    {
        var dbFactory = new TestDbFactory();

        var firstExpenseService = new ExpenseService(dbFactory, DepartmentBudgets.StartingBudgets());
        var firstFundingService = new FundingRequestService(dbFactory, firstExpenseService);

        decimal initialEmsBudget = firstExpenseService.GetAllocated("EMS")!.Value;

        var created = firstFundingService.Create(
            "EMS",
            25_000m,
            "Ambulance defibrillator upgrade",
            urgent: true,
            requisitionNumber: "REQ-100",
            role: "Paramedic",
            positions: 2);

        var decision = firstFundingService.Decide(created.Id, approved: true);
        Assert.Equal(FundingDecisionOutcome.Success, decision.Outcome);
        Assert.NotNull(decision.Request);

        firstFundingService.MarkHrNotified(decision.Request!);

        // Verify directly via a brand-new DbContext instance.
        using (var verifyDb = dbFactory.CreateDbContext())
        {
            var entity = Assert.Single(verifyDb.FundingRequests.AsNoTracking());
            Assert.Equal(created.Id, entity.Id);
            Assert.Equal("EMS", entity.DepartmentCode);
            Assert.Equal(25_000m, entity.Amount);
            Assert.Equal(FundingRequestStatus.Approved, entity.Status);
            Assert.NotNull(entity.DecidedAtUtc);
            Assert.Equal("REQ-100", entity.RequisitionNumber);
            Assert.Equal("Paramedic", entity.Role);
            Assert.Equal(2, entity.Positions);
            Assert.True(entity.HrNotified);
        }

        // Simulate a full API restart using new service instances over the same database.
        var restartedExpenseService = new ExpenseService(dbFactory, DepartmentBudgets.StartingBudgets());
        var restartedFundingService = new FundingRequestService(dbFactory, restartedExpenseService);

        var persisted = Assert.Single(restartedFundingService.GetAll());
        Assert.Equal(created.Id, persisted.Id);
        Assert.Equal(FundingRequestStatus.Approved, persisted.Status);
        Assert.True(persisted.HrNotified);
        Assert.Equal(initialEmsBudget + 25_000m, restartedExpenseService.GetAllocated("EMS"));
        Assert.Equal(7, DepartmentBudgets.All.Count(d => restartedExpenseService.GetAllocated(d.Code).HasValue));
    }

    [Fact]
    public void RevenueRecord_SurvivesNewDbContextAndServiceRestart()
    {
        var dbFactory = new TestDbFactory();
        var firstRevenueService = new RevenueService(dbFactory);
        var dueDate = new DateOnly(2026, 11, 15);

        var fineResult = firstRevenueService.RecordRevenue(
            "FINES",
            "SEC",
            175.50m,
            "Overdue parking violation",
            residentId: "RES-900",
            dueDate: dueDate);
        var fareResult = firstRevenueService.RecordRevenue(
            "FARES",
            "TRANSIT",
            42.25m,
            "Transit pass batch");

        Assert.True(fineResult.Approved);
        Assert.True(fareResult.Approved);

        bool updated = firstRevenueService.UpdateOverdueNoticeStatus(fineResult.Revenue!.Id, "Sent");
        Assert.True(updated);

        // Verify directly via a brand-new DbContext instance.
        using (var verifyDb = dbFactory.CreateDbContext())
        {
            Assert.Equal(2, verifyDb.Revenues.Count());
            var fineEntity = verifyDb.Revenues.AsNoTracking().Single(r => r.Id == fineResult.Revenue.Id);
            Assert.Equal("FINES", fineEntity.Source);
            Assert.Equal("SEC", fineEntity.DepartmentCode);
            Assert.Equal(175.50m, fineEntity.Amount);
            Assert.Equal("RES-900", fineEntity.ResidentId);
            Assert.Equal(dueDate, fineEntity.DueDate);
            Assert.Equal("Sent", fineEntity.OverdueNoticeStatus);
        }

        // Simulate an API restart with a new RevenueService over the same database.
        var restartedRevenueService = new RevenueService(dbFactory);
        var revenues = restartedRevenueService.GetRevenues();

        Assert.Equal(2, revenues.Length);
        Assert.Equal(fineResult.Revenue.Id, revenues[0].Id);
        Assert.Equal("Sent", revenues[0].OverdueNoticeStatus);
        Assert.Equal(fareResult.Revenue!.Id, revenues[1].Id);

        var summary = restartedRevenueService.GetRevenueSummary();
        Assert.Equal(175.50m, summary["FINES"]);
        Assert.Equal(42.25m, summary["FARES"]);
    }

    [Fact]
    public void SqlServerContext_DiscoversInitialCreateMigration()
    {
        var designFactory = new AppDbContextDesignTimeFactory();
        using var db = designFactory.CreateDbContext(Array.Empty<string>());

        Assert.True(db.Database.IsSqlServer());
        var migrations = db.Database.GetMigrations().ToList();
        Assert.Contains(migrations, m => m.EndsWith("_InitialCreate", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Startup_WhenSqlServerNotConfiguredInProduction_DoesNotCrashAndReturnsJson500()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
                builder.UseSetting("ConnectionStrings:Default", "");
            });

        using var client = factory.CreateClient();

        // Host stays alive so /health does not crash with an unhandled startup failure (#52).
        var healthResponse = await client.GetAsync("/health");
        Assert.NotEqual(HttpStatusCode.BadGateway, healthResponse.StatusCode);

        // Database endpoints return standardized JSON 500 ApiError when SQL Server is unavailable.
        var budgetsResponse = await client.GetAsync("/api/budget/v1/budgets");
        Assert.Equal(HttpStatusCode.InternalServerError, budgetsResponse.StatusCode);

        var apiError = await budgetsResponse.Content.ReadFromJsonAsync<ApiError>();
        Assert.NotNull(apiError);
        Assert.Equal("internal_error", apiError!.Error);
        Assert.False(string.IsNullOrWhiteSpace(apiError.TraceId));
    }
}
