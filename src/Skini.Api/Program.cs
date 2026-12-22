using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using System.Text.Json.Serialization;
using Npgsql;
using Skini.Common;
using Skini.Core;
using Skini.Data;
using Skini.Data.Repositories;

var builder = WebApplication.CreateBuilder(args);
var directory = new DirectoryInfo(builder.Environment.ContentRootPath);
while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Directory.Build.props")))
    directory = directory.Parent;
var repositoryRoot = directory?.FullName ?? builder.Environment.ContentRootPath;
builder.Configuration.AddJsonFile(Path.Combine(repositoryRoot, ".local", "appsettings.Local.json"), optional: true)
    .AddEnvironmentVariables();
builder.Services.AddDbContextFactory<SkiniDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Skini")));
builder.Services.AddScoped<SkiniRepositoryFactory>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<IPasswordHasher<AppUser>, PasswordHasher<AppUser>>();
builder.Services.AddScoped<UserProvider>();
builder.Services.AddScoped<EntryProvider>();
builder.Services.AddScoped<FileProvider>();
builder.Services.AddScoped<CleanupProvider>();
builder.Services.AddScoped<AuditProvider>();
builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection("Storage"));
builder.Services.PostConfigure<StorageOptions>(o => o.Root = Path.GetFullPath(o.Root, repositoryRoot));
builder.Services.AddControllers().AddJsonOptions(o =>
    o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase, false)));
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddConcurrencyLimiter("uploads", limiter => { limiter.PermitLimit = 1; limiter.QueueLimit = 0; });
});
var app = builder.Build();
app.Use(async (context, next) =>
{
    try { await next(); }
    catch (Exception ex) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
    {
        var (status, message) = ex switch
        {
            DomainException domain => (domain.StatusCode, domain.Message),
            DbUpdateException { InnerException: PostgresException { SqlState: "23505" } } => (409, "Такая запись уже существует."),
            DbUpdateException { InnerException: PostgresException { SqlState: "23514" or "22001" } } => (400, "Данные нарушают ограничения базы."),
            NpgsqlException or DbUpdateException => (503, "База данных временно недоступна."),
            _ => (500, "Внутренняя ошибка сервера.")
        };
        if (status >= 500) app.Logger.LogError(ex, "Request failed: {Path}", context.Request.Path);
        context.Response.StatusCode = status;
        if (status == 429) context.Response.Headers.RetryAfter = "60";
        await context.Response.WriteAsJsonAsync(new Microsoft.AspNetCore.Mvc.ProblemDetails { Status = status, Title = message });
    }
});
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
app.UseRateLimiter();
app.MapGet("/health", async (IDbContextFactory<SkiniDbContext> factory, CancellationToken ct) =>
{
    await using var db = await factory.CreateDbContextAsync(ct);
    return await db.Database.CanConnectAsync(ct) ? Results.Ok(new { status = "ready", application = "Skini" })
        : Results.StatusCode(503);
});
app.MapControllers();
if (builder.Configuration.GetValue<bool>("Bootstrap:Enabled"))
{
    using var scope = app.Services.CreateScope();
    var config = builder.Configuration.GetSection("Bootstrap");
    await scope.ServiceProvider.GetRequiredService<UserProvider>().SeedAdminAsync(new CreateUserRequest(
        config["Login"] ?? "admin", config["DisplayName"] ?? "Administrator",
        config["Password"] ?? throw new InvalidOperationException("Bootstrap password is required."), UserRole.Admin));
}
app.Run();
public partial class Program;
