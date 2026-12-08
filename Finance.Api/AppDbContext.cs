using Finance.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Finance.Api.Data;

/// <summary>
/// Database entity representing an approved department expense.
/// </summary>
public class ExpenseEntity
{
    /// <summary>Auto-increment sequence key preserving insertion order.</summary>
    public long Seq { get; set; }

    /// <summary>Public unique identifier of the expense.</summary>
    public Guid Id { get; set; }

    /// <summary>Normalized department code (for example, EMS or TRANSIT).</summary>
    public string DepartmentCode { get; set; } = "";

    /// <summary>Expense amount in CAD.</summary>
    public decimal Amount { get; set; }

    /// <summary>Human-readable expense description.</summary>
    public string Description { get; set; } = "";

    /// <summary>UTC timestamp when the expense was recorded.</summary>
    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// Database entity representing a city department's yearly budget allocation.
/// </summary>
public class BudgetEntity
{
    /// <summary>Primary key department code (for example, EMS or HR).</summary>
    public string DepartmentCode { get; set; } = "";

    /// <summary>Current yearly allocated budget in CAD.</summary>
    public decimal Allocated { get; set; }

    /// <summary>UTC timestamp when the budget row was created.</summary>
    public DateTime CreatedAtUtc { get; set; }

    /// <summary>UTC timestamp when the budget row was last updated.</summary>
    public DateTime UpdatedAtUtc { get; set; }
}

/// <summary>
/// BF-09: Database entity representing a department funding request.
/// </summary>
public class FundingRequestEntity
{
    /// <summary>Auto-increment sequence key preserving insertion order.</summary>
    public long Seq { get; set; }

    /// <summary>Public unique identifier of the funding request.</summary>
    public Guid Id { get; set; }

    /// <summary>Normalized department code requesting funds.</summary>
    public string DepartmentCode { get; set; } = "";

    /// <summary>Requested funding amount in CAD.</summary>
    public decimal Amount { get; set; }

    /// <summary>Business justification for the funding request.</summary>
    public string Reason { get; set; } = "";

    /// <summary>Whether the funding request is flagged as urgent.</summary>
    public bool Urgent { get; set; }

    /// <summary>UTC timestamp when the funding request was submitted.</summary>
    public DateTime CreatedAtUtc { get; set; }

    /// <summary>Current decision status (Pending, Approved, or Rejected).</summary>
    public FundingRequestStatus Status { get; set; }

    /// <summary>UTC timestamp when a Finance Manager approved or rejected the request.</summary>
    public DateTime? DecidedAtUtc { get; set; }

    /// <summary>Optional HR requisition number associated with the request.</summary>
    public string? RequisitionNumber { get; set; }

    /// <summary>Optional HR job role associated with the requisition.</summary>
    public string? Role { get; set; }

    /// <summary>Optional number of HR positions requested.</summary>
    public int? Positions { get; set; }

    /// <summary>Whether the HR service was notified of the funding decision.</summary>
    public bool? HrNotified { get; set; }
}

/// <summary>
/// BF-09: Database entity representing a recorded city revenue transaction.
/// </summary>
public class RevenueEntity
{
    /// <summary>Auto-increment sequence key preserving insertion order.</summary>
    public long Seq { get; set; }

    /// <summary>Public unique identifier of the revenue record.</summary>
    public Guid Id { get; set; }

    /// <summary>Revenue source category (FINES, FARES, BILLS, or FEES).</summary>
    public string Source { get; set; } = "";

    /// <summary>Normalized department code associated with the revenue.</summary>
    public string DepartmentCode { get; set; } = "";

    /// <summary>Revenue amount in CAD.</summary>
    public decimal Amount { get; set; }

    /// <summary>Description of the revenue record.</summary>
    public string Description { get; set; } = "";

    /// <summary>UTC timestamp when the revenue was recorded.</summary>
    public DateTime CreatedAtUtc { get; set; }

    /// <summary>Optional resident identifier for FINES records.</summary>
    public string? ResidentId { get; set; }

    /// <summary>Optional due date for FINES records.</summary>
    public DateOnly? DueDate { get; set; }

    /// <summary>Status of overdue notice delivery to Security (Sent or Failed).</summary>
    public string? OverdueNoticeStatus { get; set; }
}

/// <summary>
/// Entity Framework Core database context for Budget &amp; Finance tables.
/// </summary>
public class AppDbContext : DbContext
{
    /// <summary>
    /// Initializes a new instance of <see cref="AppDbContext"/>.
    /// </summary>
    /// <param name="options">Database context configuration options.</param>
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    /// <summary>Approved department expenses table.</summary>
    public DbSet<ExpenseEntity> Expenses => Set<ExpenseEntity>();

    /// <summary>Department yearly budgets table.</summary>
    public DbSet<BudgetEntity> Budgets => Set<BudgetEntity>();

    /// <summary>Department funding requests table (BF-09).</summary>
    public DbSet<FundingRequestEntity> FundingRequests => Set<FundingRequestEntity>();

    /// <summary>Recorded city revenue table (BF-09).</summary>
    public DbSet<RevenueEntity> Revenues => Set<RevenueEntity>();

    /// <summary>
    /// Configures keys, indexes, column lengths, and decimal precision for all entities.
    /// </summary>
    /// <param name="modelBuilder">EF Core model builder.</param>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ExpenseEntity>(e =>
        {
            e.HasKey(x => x.Seq);
            e.Property(x => x.Seq).ValueGeneratedOnAdd();
            e.HasIndex(x => x.Id).IsUnique();
            e.Property(x => x.DepartmentCode).HasMaxLength(20);
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.HasIndex(x => x.DepartmentCode);
        });

        modelBuilder.Entity<BudgetEntity>(b =>
        {
            b.HasKey(x => x.DepartmentCode);
            b.Property(x => x.DepartmentCode).HasMaxLength(20);
            b.Property(x => x.Allocated).HasPrecision(18, 2);
        });

        modelBuilder.Entity<FundingRequestEntity>(f =>
        {
            f.HasKey(x => x.Seq);
            f.Property(x => x.Seq).ValueGeneratedOnAdd();
            f.HasIndex(x => x.Id).IsUnique();
            f.Property(x => x.DepartmentCode).HasMaxLength(20);
            f.Property(x => x.Amount).HasPrecision(18, 2);
            f.Property(x => x.RequisitionNumber).HasMaxLength(128);
            f.Property(x => x.Role).HasMaxLength(256);
            f.HasIndex(x => x.DepartmentCode);
        });

        modelBuilder.Entity<RevenueEntity>(r =>
        {
            r.HasKey(x => x.Seq);
            r.Property(x => x.Seq).ValueGeneratedOnAdd();
            r.HasIndex(x => x.Id).IsUnique();
            r.Property(x => x.Source).HasMaxLength(20);
            r.Property(x => x.DepartmentCode).HasMaxLength(20);
            r.Property(x => x.Amount).HasPrecision(18, 2);
            r.Property(x => x.ResidentId).HasMaxLength(128);
            r.Property(x => x.OverdueNoticeStatus).HasMaxLength(32);
            r.HasIndex(x => x.Source);
            r.HasIndex(x => x.DepartmentCode);
        });
    }
}

/// <summary>
/// Design-time factory enabling EF Core CLI tools to scaffold SQL Server migrations without connection strings.
/// </summary>
public class AppDbContextDesignTimeFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    /// <summary>
    /// Creates an <see cref="AppDbContext"/> configured with the SQL Server provider for design-time migration generation.
    /// </summary>
    /// <param name="args">Command-line arguments.</param>
    /// <returns>A configured <see cref="AppDbContext"/> instance.</returns>
    public AppDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer()
            .Options;

        return new AppDbContext(options);
    }
}
