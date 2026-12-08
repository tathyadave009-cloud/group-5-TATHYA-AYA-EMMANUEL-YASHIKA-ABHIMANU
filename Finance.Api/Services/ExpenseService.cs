using Finance.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Finance.Api.Services;

/// <summary>
/// Represents an approved department expense returned by the API.
/// </summary>
public record Expense(
    Guid Id,
    string DepartmentCode,
    decimal Amount,
    string Description,
    DateTime CreatedAtUtc);

/// <summary>
/// Result of attempting to record a department expense.
/// </summary>
public record ExpenseResult(
    bool Approved,
    string Message,
    decimal? RemainingBudget,
    Expense? Expense);

/// <summary>
/// BF-06: Result returned when Finance updates a department's yearly budget.
/// </summary>
public record BudgetChangeResult(
    bool Success,
    string Message);

/// <summary>
/// BF-14: Paginated list of department expenses.
/// </summary>
public record ExpensePage(
    Expense[] Items,
    int Page,
    int PageSize,
    int TotalCount);

/// <summary>
/// Manages department budgets and expenses in <see cref="AppDbContext"/>, including database migration and seeding on startup.
/// </summary>
public class ExpenseService : IBudgetFundingService
{
    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly Dictionary<string, decimal> _startingBudgets;
    private readonly object _lock = new();
    private bool _initialized;

    /// <summary>
    /// Initializes a new instance of <see cref="ExpenseService"/>, applying migrations (on SQL Server) or creating the schema (on in-memory databases) and seeding initial department budgets.
    /// </summary>
    /// <param name="dbFactory">Factory for creating <see cref="AppDbContext"/> instances.</param>
    /// <param name="budgets">Initial department codes and allocated amounts to seed if not present.</param>
    public ExpenseService(
        IDbContextFactory<AppDbContext> dbFactory,
        Dictionary<string, decimal> budgets)
    {
        _dbFactory = dbFactory;
        _startingBudgets = budgets;
        InitializeDatabase();
    }

    /// <summary>
    /// BF-09: Applies EF Core migrations when SQL Server is used (or <c>EnsureCreated</c> for in-memory tests) and seeds the 7 department budgets.
    /// </summary>
    public void InitializeDatabase()
    {
        lock (_lock)
        {
            if (_initialized)
                return;

            using var db = _dbFactory.CreateDbContext();
            if (db.Database.IsSqlServer())
            {
                db.Database.Migrate();
            }
            else
            {
                db.Database.EnsureCreated();
            }

            // Seed only departments that are not in the database yet,
            // so budget changes survive a restart.
            foreach (var (code, amount) in _startingBudgets)
            {
                string key = code.Trim().ToUpperInvariant();
                if (!db.Budgets.Any(b => b.DepartmentCode == key))
                {
                    db.Budgets.Add(new BudgetEntity
                    {
                        DepartmentCode = key,
                        Allocated = amount,
                        CreatedAtUtc = DateTime.UtcNow,
                        UpdatedAtUtc = DateTime.UtcNow
                    });
                }
            }

            db.SaveChanges();
            _initialized = true;
        }
    }

    private static decimal SpentFor(AppDbContext db, string code) =>
        db.Expenses
            .Where(e => e.DepartmentCode == code)
            .Sum(e => (decimal?)e.Amount) ?? 0m;

    private static Expense ToExpense(ExpenseEntity e) =>
        new(
            e.Id,
            e.DepartmentCode,
            e.Amount,
            e.Description,
            DateTime.SpecifyKind(e.CreatedAtUtc, DateTimeKind.Utc));

    /// <summary>
    /// Validates and records a department expense if sufficient budget remains.
    /// </summary>
    public ExpenseResult RecordExpense(
        string? departmentCode,
        decimal amount,
        string? description)
    {
        if (string.IsNullOrWhiteSpace(departmentCode))
            return new(false, "Department code is required.", null, null);

        if (amount <= 0)
            return new(false, "Amount must be greater than zero.", null, null);

        if (decimal.Round(amount, 2) != amount)
            return new(false, "Amount must have at most two decimal places.", null, null);

        if (string.IsNullOrWhiteSpace(description))
            return new(false, "Description is required.", null, null);

        string code = departmentCode.Trim().ToUpperInvariant();

        // Check and save together to prevent simultaneous overspending.
        lock (_lock)
        {
            using var db = _dbFactory.CreateDbContext();

            var budget = db.Budgets.Find(code);
            if (budget == null)
                return new(false, "Unknown department code.", null, null);

            decimal remaining = budget.Allocated - SpentFor(db, code);

            if (amount > remaining)
                return new(false, "Expense exceeds the remaining budget.", remaining, null);

            var expense = new Expense(
                Guid.NewGuid(),
                code,
                amount,
                description.Trim(),
                DateTime.UtcNow);

            db.Expenses.Add(new ExpenseEntity
            {
                Id = expense.Id,
                DepartmentCode = expense.DepartmentCode,
                Amount = expense.Amount,
                Description = expense.Description,
                CreatedAtUtc = expense.CreatedAtUtc
            });
            db.SaveChanges();

            return new(true, "Expense approved.", remaining - amount, expense);
        }
    }

    /// <summary>
    /// Returns the remaining budget for a department, or <c>null</c> if the department is unknown.
    /// </summary>
    public decimal? GetRemainingBudget(string departmentCode)
    {
        string code = departmentCode.Trim().ToUpperInvariant();

        lock (_lock)
        {
            using var db = _dbFactory.CreateDbContext();

            var budget = db.Budgets.Find(code);
            if (budget == null)
                return null;

            return budget.Allocated - SpentFor(db, code);
        }
    }

    /// <summary>
    /// BF-06: Returns the department's current yearly allocated budget, or <c>null</c> if unknown.
    /// </summary>
    public decimal? GetAllocated(string departmentCode)
    {
        string code = departmentCode.Trim().ToUpperInvariant();

        lock (_lock)
        {
            using var db = _dbFactory.CreateDbContext();

            var budget = db.Budgets.Find(code);
            return budget?.Allocated;
        }
    }

    /// <summary>
    /// BF-06: Updates a department's yearly budget allocation, refusing amounts below what is already spent.
    /// </summary>
    public BudgetChangeResult SetAllocation(
        string? departmentCode,
        decimal newAllocated)
    {
        if (string.IsNullOrWhiteSpace(departmentCode))
            return new(false, "Department code is required.");

        if (newAllocated <= 0)
            return new(false, "New budget must be greater than zero.");

        if (decimal.Round(newAllocated, 2) != newAllocated)
            return new(false, "New budget must have at most two decimal places.");

        string code = departmentCode.Trim().ToUpperInvariant();

        lock (_lock)
        {
            using var db = _dbFactory.CreateDbContext();

            var budget = db.Budgets.Find(code);
            if (budget == null)
                return new(false, "Unknown department code.");

            decimal spent = SpentFor(db, code);

            if (newAllocated < spent)
            {
                return new(
                    false,
                    $"New budget is lower than what is already spent ({spent:N2}).");
            }

            budget.Allocated = newAllocated;
            budget.UpdatedAtUtc = DateTime.UtcNow; // BF-22
            db.SaveChanges();

            return new(true, "Budget updated.");
        }
    }

    /// <summary>
    /// BF-07: Adds approved funding request funds to a department's yearly budget.
    /// </summary>
    public void AddFunds(string departmentCode, decimal amount)
    {
        if (string.IsNullOrWhiteSpace(departmentCode))
            throw new ArgumentException("Department code is required.");

        if (amount <= 0)
            throw new ArgumentException("Amount must be greater than zero.");

        if (decimal.Round(amount, 2) != amount)
            throw new ArgumentException("Amount must have at most two decimal places.");

        string code = departmentCode.Trim().ToUpperInvariant();

        lock (_lock)
        {
            using var db = _dbFactory.CreateDbContext();

            var budget = db.Budgets.Find(code);
            if (budget == null)
                throw new ArgumentException("Unknown department code.");

            budget.Allocated += amount;
            budget.UpdatedAtUtc = DateTime.UtcNow; // BF-22
            db.SaveChanges();
        }
    }

    /// <summary>
    /// Returns all recorded expenses ordered by insertion sequence.
    /// </summary>
    public Expense[] GetExpenses()
    {
        lock (_lock)
        {
            using var db = _dbFactory.CreateDbContext();

            return db.Expenses
                .AsNoTracking()
                .OrderBy(e => e.Seq)
                .AsEnumerable()
                .Select(ToExpense)
                .ToArray();
        }
    }

    /// <summary>
    /// BF-14: Returns a paginated list of expenses, optionally filtered by department, newest first.
    /// </summary>
    public ExpensePage GetExpenses(
        string? departmentCode,
        int page,
        int pageSize)
    {
        if (page < 1)
            throw new ArgumentOutOfRangeException(nameof(page), "Page must be at least 1.");

        if (pageSize < 1 || pageSize > 100)
            throw new ArgumentOutOfRangeException(
                nameof(pageSize),
                "Page size must be between 1 and 100.");

        lock (_lock)
        {
            using var db = _dbFactory.CreateDbContext();

            IQueryable<ExpenseEntity> query = db.Expenses.AsNoTracking();

            if (!string.IsNullOrWhiteSpace(departmentCode))
            {
                string code = departmentCode.Trim().ToUpperInvariant();

                if (!db.Budgets.Any(b => b.DepartmentCode == code))
                {
                    throw new ArgumentException(
                        "Unknown department code.",
                        nameof(departmentCode));
                }

                query = query.Where(e => e.DepartmentCode == code);
            }

            int totalCount = query.Count();

            Expense[] items = query
                .OrderByDescending(e => e.Seq)   // newest first
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .AsEnumerable()
                .Select(ToExpense)
                .ToArray();

            return new ExpensePage(items, page, pageSize, totalCount);
        }
    }
}
