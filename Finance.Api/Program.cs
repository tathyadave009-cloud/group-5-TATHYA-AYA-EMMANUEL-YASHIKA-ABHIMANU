using Finance.Api.Auth;
using Finance.Api.Data;
using Finance.Api.Models;
using Finance.Api.Services;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers()
    .ConfigureApiBehaviorOptions(options =>
    {
        options.InvalidModelStateResponseFactory = context =>
        {
            var errors = context.ModelState.Values
                .SelectMany(v => v.Errors)
                .Select(e => string.IsNullOrWhiteSpace(e.ErrorMessage) ? "Invalid input." : e.ErrorMessage)
                .ToList();

            string message = errors.Count > 0
                ? string.Join("; ", errors)
                : "Invalid or malformed request payload.";

            var apiError = new ApiError(
                "bad_request",
                message,
                context.HttpContext.TraceIdentifier);

            return new BadRequestObjectResult(apiError);
        };
    });

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    // BF-10: lets you paste the Registration token in Swagger (Authorize button).
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Token from Registration's POST /api/Login/authenticate"
    });
    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
            },
            Array.Empty<string>()
        }
    });
});

// BF-10: login and roles from Registration (on when Registration:BaseUrl or Jwt:Key is set).
builder.Services.AddFinanceAuth(builder.Configuration);
builder.Services.AddHttpContextAccessor();

builder.Services.AddCors(options =>
    options.AddDefaultPolicy(policy =>
        policy
            .AllowAnyOrigin()
            .AllowAnyHeader()
            .AllowAnyMethod()));

// Database: SQL Server when a connection string is set (Azure).
// In Development with no connection string, use an in-memory database
// (local runs and GitHub tests have no SQL Server).
var connectionString = builder.Configuration.GetConnectionString("Default");
var inMemoryDbName = $"finance-{Guid.NewGuid()}";

builder.Services.AddDbContextFactory<AppDbContext>(options =>
{
    if (builder.Environment.IsDevelopment() && string.IsNullOrWhiteSpace(connectionString))
        options.UseInMemoryDatabase(inMemoryDbName);
    else
        // The free Azure SQL database pauses when nobody uses it and takes up to a minute to wake up,
        // so retry short connection failures instead of failing the request.
        options.UseSqlServer(connectionString, sql =>
            sql.EnableRetryOnFailure(
                maxRetryCount: 6,
                maxRetryDelay: TimeSpan.FromSeconds(15),
                errorNumbersToAdd: null));
});

builder.Services.AddSingleton<ExpenseService>(sp =>
    new ExpenseService(
        sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
        DepartmentBudgets.StartingBudgets(),
        sp.GetService<IHttpContextAccessor>()));

builder.Services.AddSingleton<IBudgetFundingService>(
    provider =>
        provider.GetRequiredService<ExpenseService>());

builder.Services.AddSingleton<FundingRequestService>(sp =>
    new FundingRequestService(
        sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
        sp.GetRequiredService<IBudgetFundingService>(),
        httpContextAccessor: sp.GetService<IHttpContextAccessor>()));

// Register the database-backed revenue service (BF-08 / BF-09 / BF-22).
builder.Services.AddSingleton<RevenueService>(sp =>
    new RevenueService(
        sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
        sp.GetService<IHttpContextAccessor>()));

// BF-20: Security notification client.
builder.Services.AddHttpClient<SecurityNotificationService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(5);
});

// BF-29: HR funding decision notification client.
builder.Services.AddHttpClient<HrClient>(client =>
{
    var baseUrl = builder.Configuration["Hr:BaseUrl"];

    if (Uri.TryCreate(baseUrl?.Trim().TrimEnd('/') + "/",
        UriKind.Absolute, out var address) &&
        (address.Scheme == Uri.UriSchemeHttps ||
         (address.Scheme == Uri.UriSchemeHttp && address.IsLoopback)))
    {
        client.BaseAddress = address;
    }
});

var app = builder.Build();

// Migrate/initialize the database and seed budgets at startup (BF-09).
// Log startup database errors instead of crashing the host so /health and API error handlers stay reachable (#52).
try
{
    app.Services.GetRequiredService<ExpenseService>();
}
catch (Exception ex)
{
    app.Logger.LogError(ex, "Database initialization failed during startup.");
}

app.UseExceptionHandler(exceptionHandlerApp =>
{
    exceptionHandlerApp.Run(async context =>
    {
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        context.Response.ContentType = "application/json";

        var exceptionHandlerPathFeature =
            context.Features.Get<IExceptionHandlerPathFeature>();
        var exception = exceptionHandlerPathFeature?.Error;

        var apiError = new ApiError(
            "internal_error",
            exception?.Message ?? "An unexpected server error occurred.",
            context.TraceIdentifier);

        await context.Response.WriteAsJsonAsync(apiError);
    });
});

app.UseCors();

// Swagger stays on in every environment so other groups can see our API on Azure (BF-18).
app.UseSwagger();
app.UseSwaggerUI();

// The main link opens the Swagger page instead of a 404.
app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();

app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

app.Run();

public partial class Program { }