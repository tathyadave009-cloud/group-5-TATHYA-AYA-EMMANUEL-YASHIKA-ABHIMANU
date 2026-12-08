using Finance.Api.Auth;
using Finance.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Finance.Api.Services;

/// <summary>
/// Represents a recorded city revenue transaction returned by the API.
/// </summary>
public record Revenue(
    Guid Id,
    string Source,
    string DepartmentCode,
    decimal Amount,
    string Description,
    DateTime CreatedAtUtc,
    string? ResidentId = null,
    DateOnly? DueDate = null,
    string? OverdueNoticeStatus = null);

/// <summary>
/// Represents the result of recording a city revenue transaction.
/// </summary>
public record RevenueResult(
    bool Approved,
    string Message,
    Revenue? Revenue);

/// <summary>
/// BF-08 / BF-09 / BF-22: Validates and persists city revenue transactions in <see cref="AppDbContext"/> with audit tracking.
/// </summary>
public class RevenueService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly IHttpContextAccessor? _httpContextAccessor;
    private readonly object _lock = new();

    private static readonly HashSet<string> ValidSources =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "FINES",
            "FARES",
            "BILLS",
            "FEES"
        };

    /// <summary>
    /// Initializes a new database-backed <see cref="RevenueService"/>.
    /// </summary>
    /// <param name="dbFactory">Factory for creating <see cref="AppDbContext"/> instances.</param>
    /// <param name="httpContextAccessor">Optional HTTP context accessor for resolving BF-22 audit actors from JWT tokens.</param>
    public RevenueService(
        IDbContextFactory<AppDbContext> dbFactory,
        IHttpContextAccessor? httpContextAccessor = null)
    {
        _dbFactory = dbFactory;
        _httpContextAccessor = httpContextAccessor;
    }

    /// <summary>
    /// Initializes a new <see cref="RevenueService"/> backed by an isolated in-memory <see cref="AppDbContext"/> for standalone unit tests.
    /// </summary>
    public RevenueService()
        : this(CreateDefaultInMemoryFactory())
    {
    }

    /// <summary>
    /// Validates and records a city revenue transaction in the database, populating BF-22 audit fields.
    /// </summary>
    public RevenueResult RecordRevenue(
        string? source,
        string? departmentCode,
        decimal amount,
        string? description,
        string? residentId = null,
        DateOnly? dueDate = null,
        string? actor = null)
    {
        if (string.IsNullOrWhiteSpace(source) ||
            !ValidSources.Contains(source.Trim()))
        {
            return new(false, "Invalid revenue source.", null);
        }

        if (string.IsNullOrWhiteSpace(departmentCode))
        {
            return new(false, "Department code is required.", null);
        }

        if (amount <= 0)
        {
            return new(false, "Amount must be greater than zero.", null);
        }

        if (decimal.Round(amount, 2) != amount)
        {
            return new(
                false,
                "Amount must have at most two decimal places.",
                null);
        }

        if (string.IsNullOrWhiteSpace(description))
        {
            return new(false, "Description is required.", null);
        }

        var department = DepartmentBudgets.Find(departmentCode);
        if (department is null)
        {
            return new(false, "Unknown department code.", null);
        }

        bool isFine = source.Trim().Equals("FINES", StringComparison.OrdinalIgnoreCase);
        DateTime now = DateTime.UtcNow;
        string resolvedActor = AuditUser.Resolve(_httpContextAccessor, actor);

        var entity = new RevenueEntity
        {
            Id = Guid.NewGuid(),
            Source = source.Trim().ToUpperInvariant(),
            DepartmentCode = department.Code,
            Amount = amount,
            Description = description.Trim(),
            CreatedBy = resolvedActor,
            CreatedAtUtc = now,
            UpdatedBy = resolvedActor,
            UpdatedAtUtc = now,
            ResidentId = isFine ? residentId?.Trim() : null,
            DueDate = isFine ? dueDate : null,
            OverdueNoticeStatus = null
        };

        lock (_lock)
        {
            using var db = _dbFactory.CreateDbContext();
            db.Revenues.Add(entity);
            db.SaveChanges();

            return new(
                true,
                "Revenue recorded successfully.",
                ToModel(entity));
        }
    }

    /// <summary>
    /// Finds a recorded revenue transaction by its public identifier.
    /// </summary>
    public Revenue? GetRevenueById(Guid id)
    {
        lock (_lock)
        {
            using var db = _dbFactory.CreateDbContext();
            var entity = db.Revenues
                .AsNoTracking()
                .FirstOrDefault(revenue => revenue.Id == id);

            return entity is null ? null : ToModel(entity);
        }
    }

    /// <summary>
    /// BF-20 / BF-22: Updates the delivery status of an overdue fine notice in the database and updates <c>UpdatedBy</c> / <c>UpdatedAtUtc</c>.
    /// </summary>
    public bool UpdateOverdueNoticeStatus(Guid id, string status, string? actor = null)
    {
        string resolvedActor = AuditUser.Resolve(_httpContextAccessor, actor);

        lock (_lock)
        {
            using var db = _dbFactory.CreateDbContext();
            var entity = db.Revenues.FirstOrDefault(revenue => revenue.Id == id);
            if (entity is null)
            {
                return false;
            }

            entity.OverdueNoticeStatus = status;
            entity.UpdatedBy = resolvedActor;
            entity.UpdatedAtUtc = DateTime.UtcNow;
            db.SaveChanges();

            return true;
        }
    }

    /// <summary>
    /// Returns all recorded revenue transactions in insertion order.
    /// </summary>
    public Revenue[] GetRevenues()
    {
        lock (_lock)
        {
            using var db = _dbFactory.CreateDbContext();
            return db.Revenues
                .AsNoTracking()
                .OrderBy(revenue => revenue.Seq)
                .AsEnumerable()
                .Select(ToModel)
                .ToArray();
        }
    }

    /// <summary>
    /// Returns total revenue grouped by source (FINES, FARES, BILLS, FEES).
    /// </summary>
    public Dictionary<string, decimal> GetRevenueSummary()
    {
        lock (_lock)
        {
            using var db = _dbFactory.CreateDbContext();
            var summary = ValidSources.ToDictionary(
                source => source,
                _ => 0m,
                StringComparer.OrdinalIgnoreCase);

            foreach (var entity in db.Revenues.AsNoTracking())
            {
                summary[entity.Source] += entity.Amount;
            }

            return summary;
        }
    }

    private static Revenue ToModel(RevenueEntity entity) =>
        new(
            entity.Id,
            entity.Source,
            entity.DepartmentCode,
            entity.Amount,
            entity.Description,
            DateTime.SpecifyKind(entity.CreatedAtUtc, DateTimeKind.Utc),
            entity.ResidentId,
            entity.DueDate,
            entity.OverdueNoticeStatus);

    private static IDbContextFactory<AppDbContext> CreateDefaultInMemoryFactory() =>
        new InMemoryDbContextFactory($"revenues-{Guid.NewGuid()}");

    private sealed class InMemoryDbContextFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options;

        public InMemoryDbContextFactory(string databaseName)
        {
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(databaseName)
                .Options;
        }

        public AppDbContext CreateDbContext() => new(_options);
    }
}
