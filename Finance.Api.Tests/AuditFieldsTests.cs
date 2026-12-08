using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Finance.Api.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Finance.Api.Tests;

/// <summary>
/// BF-22 tests verifying CreatedBy, CreatedAtUtc, UpdatedBy, and UpdatedAtUtc audit fields
/// on budgets, expenses, funding requests, and revenue for both JWT users and service-to-service calls.
/// </summary>
public class AuditFieldsTests
{
    private const string TestJwtBase = "bf22-audit-test-signing-material-32-chars!";
    private const string Issuer = "cm-registration-audit-test";
    private const string Audience = "cm-finance-audit-test";

    private static WebApplicationFactory<Program> CreateSecuredFactory() =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Jwt:Key", TestJwtBase);
            builder.UseSetting("Jwt:Issuer", Issuer);
            builder.UseSetting("Jwt:Audience", Audience);
        });

    private static string CreateJwt(string username, string role = "Manager")
    {
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestJwtBase)),
            SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: Issuer,
            audience: Audience,
            claims: new[]
            {
                new Claim(ClaimTypes.Name, username),
                new Claim(ClaimTypes.Role, role)
            },
            expires: DateTime.UtcNow.AddMinutes(15),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    [Fact]
    public async Task Budgets_SeededAsService_AndUpdatedByJwtManager()
    {
        using var factory = CreateSecuredFactory();
        using var client = factory.CreateClient();
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();

        DateTime initialUpdatedAt;
        using (var db = dbFactory.CreateDbContext())
        {
            var seeded = db.Budgets.AsNoTracking().ToList();
            Assert.Equal(7, seeded.Count);
            Assert.All(seeded, b =>
            {
                Assert.Equal("service", b.CreatedBy);
                Assert.Equal("service", b.UpdatedBy);
                Assert.True(b.CreatedAtUtc > DateTime.MinValue);
                Assert.True(b.UpdatedAtUtc >= b.CreatedAtUtc);
            });
            initialUpdatedAt = seeded.Single(b => b.DepartmentCode == "EMS").UpdatedAtUtc;
        }

        using var updateRequest = new HttpRequestMessage(HttpMethod.Put, "/api/budget/v1/budgets/EMS")
        {
            Content = JsonContent.Create(new { allocated = 5_250_000m })
        };
        updateRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateJwt("tathya", "Manager"));

        using var response = await client.SendAsync(updateRequest);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using (var db = dbFactory.CreateDbContext())
        {
            var ems = db.Budgets.AsNoTracking().Single(b => b.DepartmentCode == "EMS");
            Assert.Equal("service", ems.CreatedBy);
            Assert.Equal("tathya", ems.UpdatedBy);
            Assert.True(ems.UpdatedAtUtc >= initialUpdatedAt);
        }
    }

    [Fact]
    public async Task Expenses_RecordServiceWhenNoToken_AndJwtNameWhenTokenProvided()
    {
        using var factory = CreateSecuredFactory();
        using var client = factory.CreateClient();
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();

        // Partner service call with no token -> "service".
        using var partnerResponse = await client.PostAsJsonAsync(
            "/api/budget/v1/expenses",
            new { departmentCode = "TRANSIT", amount = 450m, description = "Bus brake pads" });
        Assert.Equal(HttpStatusCode.Created, partnerResponse.StatusCode);

        // Logged-in Finance user call with JWT -> username from JWT.
        using var userRequest = new HttpRequestMessage(HttpMethod.Post, "/api/budget/v1/expenses")
        {
            Content = JsonContent.Create(new { departmentCode = "FIN", amount = 120m, description = "Audit ledger paper" })
        };
        userRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateJwt("financemanager", "Manager"));
        using var userResponse = await client.SendAsync(userRequest);
        Assert.Equal(HttpStatusCode.Created, userResponse.StatusCode);

        using var db = dbFactory.CreateDbContext();
        var transitExpense = db.Expenses.AsNoTracking().Single(e => e.DepartmentCode == "TRANSIT");
        Assert.Equal("service", transitExpense.CreatedBy);
        Assert.Equal("service", transitExpense.UpdatedBy);
        Assert.True(transitExpense.CreatedAtUtc > DateTime.MinValue);
        Assert.Equal(transitExpense.CreatedAtUtc, transitExpense.UpdatedAtUtc);

        var finExpense = db.Expenses.AsNoTracking().Single(e => e.DepartmentCode == "FIN");
        Assert.Equal("financemanager", finExpense.CreatedBy);
        Assert.Equal("financemanager", finExpense.UpdatedBy);
        Assert.True(finExpense.CreatedAtUtc > DateTime.MinValue);
        Assert.Equal(finExpense.CreatedAtUtc, finExpense.UpdatedAtUtc);
    }

    [Fact]
    public async Task FundingRequests_CreatedByService_AndUpdatedByApprovingJwtManager()
    {
        using var factory = CreateSecuredFactory();
        using var client = factory.CreateClient();
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();

        // Maintenance submits a funding request service-to-service without a user JWT.
        using var createResponse = await client.PostAsJsonAsync(
            "/api/budget/v1/funding-requests",
            new { departmentCode = "UTIL", amount = 15_000m, reason = "Water main valve repair", urgent = true });
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);

        using var createdJson = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync());
        Guid requestId = createdJson.RootElement.GetProperty("id").GetGuid();

        using (var db = dbFactory.CreateDbContext())
        {
            var pending = db.FundingRequests.AsNoTracking().Single(r => r.Id == requestId);
            Assert.Equal("service", pending.CreatedBy);
            Assert.Equal("service", pending.UpdatedBy);
            Assert.True(pending.CreatedAtUtc > DateTime.MinValue);
            Assert.Equal(pending.CreatedAtUtc, pending.UpdatedAtUtc);
        }

        // Finance Manager approves the request with a JWT.
        using var decideRequest = new HttpRequestMessage(
            HttpMethod.Put,
            $"/api/budget/v1/funding-requests/{requestId}/decision")
        {
            Content = JsonContent.Create(new { approved = true })
        };
        decideRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateJwt("tathya", "Manager"));

        using var decideResponse = await client.SendAsync(decideRequest);
        Assert.Equal(HttpStatusCode.OK, decideResponse.StatusCode);

        using (var db = dbFactory.CreateDbContext())
        {
            var decided = db.FundingRequests.AsNoTracking().Single(r => r.Id == requestId);
            Assert.Equal("service", decided.CreatedBy);
            Assert.Equal("tathya", decided.UpdatedBy);
            Assert.True(decided.UpdatedAtUtc >= decided.CreatedAtUtc);

            var utilBudget = db.Budgets.AsNoTracking().Single(b => b.DepartmentCode == "UTIL");
            Assert.Equal("service", utilBudget.CreatedBy);
            Assert.Equal("tathya", utilBudget.UpdatedBy);
        }
    }

    [Fact]
    public async Task Revenue_FillsAuditFieldsOnCreateAndOnOverdueNoticeUpdate()
    {
        using var factory = CreateSecuredFactory();
        using var client = factory.CreateClient();
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();

        string overdueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-7)).ToString("yyyy-MM-dd");

        // Record revenue without a token -> "service".
        using var createResponse = await client.PostAsJsonAsync(
            "/api/budget/v1/revenue",
            new
            {
                source = "FINES",
                departmentCode = "SEC",
                amount = 125m,
                description = "Overdue street parking fine",
                residentId = "RES-777",
                dueDate = overdueDate
            });
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);

        using var createdJson = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync());
        Guid revenueId = createdJson.RootElement.GetProperty("revenue").GetProperty("id").GetGuid();

        using (var db = dbFactory.CreateDbContext())
        {
            var created = db.Revenues.AsNoTracking().Single(r => r.Id == revenueId);
            Assert.Equal("service", created.CreatedBy);
            Assert.Equal("service", created.UpdatedBy);
            Assert.True(created.CreatedAtUtc > DateTime.MinValue);
            Assert.Equal(created.CreatedAtUtc, created.UpdatedAtUtc);
        }

        // Authenticated user triggers overdue notice -> UpdatedBy becomes the JWT user.
        using var noticeRequest = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/budget/v1/revenue/{revenueId}/overdue-notice");
        noticeRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateJwt("tathya", "Manager"));

        using var noticeResponse = await client.SendAsync(noticeRequest);
        Assert.Equal(HttpStatusCode.OK, noticeResponse.StatusCode);

        using (var db = dbFactory.CreateDbContext())
        {
            var updated = db.Revenues.AsNoTracking().Single(r => r.Id == revenueId);
            Assert.Equal("service", updated.CreatedBy);
            Assert.Equal("tathya", updated.UpdatedBy);
            Assert.True(updated.UpdatedAtUtc >= updated.CreatedAtUtc);
        }
    }

    [Fact]
    public void SqlServerContext_DiscoversAddAuditFieldsMigration()
    {
        var designFactory = new AppDbContextDesignTimeFactory();
        using var db = designFactory.CreateDbContext(Array.Empty<string>());

        var migrations = db.Database.GetMigrations().ToList();
        Assert.Contains(migrations, m => m.EndsWith("_InitialCreate", StringComparison.Ordinal));
        Assert.Contains(migrations, m => m.EndsWith("_AddAuditFields", StringComparison.Ordinal));
    }
}
