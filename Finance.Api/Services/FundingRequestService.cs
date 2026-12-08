using Finance.Api.Auth;
using Finance.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Finance.Api.Services;

/// <summary>
/// Decision status of a department funding request.
/// </summary>
public enum FundingRequestStatus
{
    Pending,
    Approved,
    Rejected
}

/// <summary>
/// Outcome of attempting to approve or reject a funding request.
/// </summary>
public enum FundingDecisionOutcome
{
    Success,
    NotFound,
    AlreadyDecided
}

/// <summary>
/// Represents a department funding request returned by the API.
/// </summary>
public record FundingRequest(
    Guid Id,
    string DepartmentCode,
    decimal Amount,
    string Reason,
    bool Urgent,
    DateTime CreatedAtUtc,
    FundingRequestStatus Status,
    DateTime? DecidedAtUtc,
    string? RequisitionNumber = null,
    string? Role = null,
    int? Positions = null)
{
    /// <summary>Whether HR was notified of the funding decision (<c>null</c> for non-HR requests).</summary>
    public bool? HrNotified { get; init; }
}

/// <summary>
/// Result of deciding a funding request.
/// </summary>
public record FundingDecisionResult(
    FundingDecisionOutcome Outcome,
    string Message,
    FundingRequest? Request);

/// <summary>
/// Abstraction for adding approved funding request amounts to a department budget.
/// </summary>
public interface IBudgetFundingService
{
    /// <summary>
    /// Adds approved funds to a department's allocated budget.
    /// </summary>
    void AddFunds(string departmentCode, decimal amount);
}

/// <summary>
/// BF-07 / BF-09 / BF-22: Manages department funding requests persisted in <see cref="AppDbContext"/> with audit tracking.
/// </summary>
public class FundingRequestService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly IBudgetFundingService _budgetFundingService;
    private readonly Func<DateTime> _utcNow;
    private readonly IHttpContextAccessor? _httpContextAccessor;
    private readonly object _lock = new();

    /// <summary>
    /// Initializes a new database-backed <see cref="FundingRequestService"/>.
    /// </summary>
    /// <param name="dbFactory">Factory for creating <see cref="AppDbContext"/> instances.</param>
    /// <param name="budgetFundingService">Service used to credit approved amounts to department budgets.</param>
    /// <param name="utcNow">Optional clock function for deterministic testing.</param>
    /// <param name="httpContextAccessor">Optional HTTP context accessor for resolving BF-22 audit actors from JWT tokens.</param>
    public FundingRequestService(
        IDbContextFactory<AppDbContext> dbFactory,
        IBudgetFundingService budgetFundingService,
        Func<DateTime>? utcNow = null,
        IHttpContextAccessor? httpContextAccessor = null)
    {
        _dbFactory = dbFactory;
        _budgetFundingService = budgetFundingService;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _httpContextAccessor = httpContextAccessor;
    }

    /// <summary>
    /// Initializes a new <see cref="FundingRequestService"/> backed by an isolated in-memory <see cref="AppDbContext"/> for standalone unit tests.
    /// </summary>
    /// <param name="budgetFundingService">Service used to credit approved amounts to department budgets.</param>
    /// <param name="utcNow">Optional clock function for deterministic testing.</param>
    public FundingRequestService(
        IBudgetFundingService budgetFundingService,
        Func<DateTime>? utcNow = null)
        : this(CreateDefaultInMemoryFactory(), budgetFundingService, utcNow)
    {
    }

    /// <summary>
    /// Validates and persists a new pending funding request, recording BF-22 <c>CreatedBy</c> and <c>UpdatedBy</c> audit fields.
    /// </summary>
    public FundingRequest Create(
        string? departmentCode,
        decimal amount,
        string? reason,
        bool urgent,
        string? requisitionNumber = null,
        string? role = null,
        int? positions = null,
        string? actor = null)
    {
        if (string.IsNullOrWhiteSpace(departmentCode))
            throw new ArgumentException("Department code is required.");

        string code = departmentCode.Trim().ToUpperInvariant();

        if (DepartmentBudgets.Find(code) is null)
            throw new ArgumentException("Unknown department code.");

        if (amount <= 0)
            throw new ArgumentException("Amount must be greater than zero.");

        if (decimal.Round(amount, 2) != amount)
            throw new ArgumentException("Amount must have at most two decimal places.");

        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("Reason is required.");

        DateTime now = _utcNow();
        string resolvedActor = AuditUser.Resolve(_httpContextAccessor, actor);

        var entity = new FundingRequestEntity
        {
            Id = Guid.NewGuid(),
            DepartmentCode = code,
            Amount = amount,
            Reason = reason.Trim(),
            Urgent = urgent,
            CreatedBy = resolvedActor,
            CreatedAtUtc = now,
            UpdatedBy = resolvedActor,
            UpdatedAtUtc = now,
            Status = FundingRequestStatus.Pending,
            DecidedAtUtc = null,
            RequisitionNumber = requisitionNumber,
            Role = role,
            Positions = positions,
            HrNotified = null
        };

        lock (_lock)
        {
            using var db = _dbFactory.CreateDbContext();
            db.FundingRequests.Add(entity);
            db.SaveChanges();
        }

        return ToModel(entity);
    }

    /// <summary>
    /// Returns all funding requests ordered by priority (urgent EMS first, then other urgent, then normal) and creation timestamp.
    /// </summary>
    public FundingRequest[] GetAll()
    {
        lock (_lock)
        {
            using var db = _dbFactory.CreateDbContext();

            return db.FundingRequests
                .AsNoTracking()
                .AsEnumerable()
                .OrderBy(GetPriority)
                .ThenBy(entity => entity.CreatedAtUtc)
                .ThenBy(entity => entity.Seq)
                .Select(ToModel)
                .ToArray();
        }
    }

    /// <summary>
    /// Approves or rejects a pending funding request, updating the department budget when approved and recording BF-22 update audit fields.
    /// </summary>
    public FundingDecisionResult Decide(Guid id, bool approved, string? actor = null)
    {
        string resolvedActor = AuditUser.Resolve(_httpContextAccessor, actor);

        lock (_lock)
        {
            using var db = _dbFactory.CreateDbContext();

            var entity = db.FundingRequests.FirstOrDefault(request => request.Id == id);

            if (entity is null)
            {
                return new(
                    FundingDecisionOutcome.NotFound,
                    "Funding request was not found.",
                    null);
            }

            if (entity.Status != FundingRequestStatus.Pending)
            {
                return new(
                    FundingDecisionOutcome.AlreadyDecided,
                    "Funding request has already been decided.",
                    ToModel(entity));
            }

            if (approved)
            {
                if (_budgetFundingService is ExpenseService expenseService)
                    expenseService.AddFunds(entity.DepartmentCode, entity.Amount, resolvedActor);
                else
                    _budgetFundingService.AddFunds(entity.DepartmentCode, entity.Amount);
            }

            DateTime now = _utcNow();

            entity.Status = approved
                ? FundingRequestStatus.Approved
                : FundingRequestStatus.Rejected;
            entity.DecidedAtUtc = now;
            entity.UpdatedBy = resolvedActor;
            entity.UpdatedAtUtc = now;
            entity.HrNotified = string.IsNullOrWhiteSpace(entity.RequisitionNumber)
                ? null
                : false;

            db.SaveChanges();

            FundingRequest decided = ToModel(entity);

            return new(
                FundingDecisionOutcome.Success,
                approved ? "Funding request approved." : "Funding request rejected.",
                decided);
        }
    }

    /// <summary>
    /// BF-29 / BF-22: Marks a decided HR funding request as notified in the database and updates audit metadata.
    /// </summary>
    public FundingRequest MarkHrNotified(FundingRequest decidedRequest, string? actor = null)
    {
        string resolvedActor = AuditUser.Resolve(_httpContextAccessor, actor);

        lock (_lock)
        {
            using var db = _dbFactory.CreateDbContext();

            var entity = db.FundingRequests.FirstOrDefault(
                request => request.Id == decidedRequest.Id);

            if (entity is null || entity.HrNotified != false)
                return decidedRequest;

            entity.HrNotified = true;
            entity.UpdatedBy = resolvedActor;
            entity.UpdatedAtUtc = _utcNow();
            db.SaveChanges();

            return ToModel(entity);
        }
    }

    private static FundingRequest ToModel(FundingRequestEntity entity) =>
        new(
            entity.Id,
            entity.DepartmentCode,
            entity.Amount,
            entity.Reason,
            entity.Urgent,
            DateTime.SpecifyKind(entity.CreatedAtUtc, DateTimeKind.Utc),
            entity.Status,
            entity.DecidedAtUtc.HasValue
                ? DateTime.SpecifyKind(entity.DecidedAtUtc.Value, DateTimeKind.Utc)
                : null,
            entity.RequisitionNumber,
            entity.Role,
            entity.Positions)
        {
            HrNotified = entity.HrNotified
        };

    private static int GetPriority(FundingRequestEntity request)
    {
        if (request.Urgent &&
            request.DepartmentCode.Equals("EMS", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        return request.Urgent ? 1 : 2;
    }

    private static IDbContextFactory<AppDbContext> CreateDefaultInMemoryFactory() =>
        new InMemoryDbContextFactory($"funding-requests-{Guid.NewGuid()}");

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
