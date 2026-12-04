using Dagforge.Api.Endpoints;
using Dagforge.Api.Grpc;
using Dagforge.Api.Hubs;
using Dagforge.Infrastructure;
using Dagforge.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Managed hosts such as Render route public traffic to the port in $PORT.
// Kestrel endpoint configuration wins over --urls, so rewrite the HTTP
// endpoint before the host reads it. The gRPC endpoint stays on 5051 for the
// worker, which runs in the same container and reaches it over loopback.
if (int.TryParse(builder.Configuration["PORT"], out var publicPort) && publicPort > 0)
{
    builder.Configuration["Kestrel:Endpoints:Http:Url"] = $"http://0.0.0.0:{publicPort}";
}

var configuredConnection = builder.Configuration.GetConnectionString("Dagforge")
    ?? builder.Configuration["DAGFORGE_CONNECTION"]
    ?? builder.Configuration["DATABASE_URL"]
    ?? throw new InvalidOperationException(
        "Set ConnectionStrings:Dagforge, DAGFORGE_CONNECTION, or DATABASE_URL.");

var connectionString = PostgresConnectionString.Normalize(configuredConnection);
builder.Services.AddDagforgeInfrastructure(connectionString);

builder.Services.AddSignalR();
builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
    policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));
builder.Services.AddGrpc(options =>
{
    options.EnableDetailedErrors = builder.Environment.IsDevelopment();
    options.MaxReceiveMessageSize = 4 * 1024 * 1024;
});
builder.Services.AddGrpcReflection();

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseCors();

app.MapGrpcService<OrchestratorGrpcService>();
app.MapGrpcReflectionService();
app.MapHub<ExecutionHub>("/hubs/executions");
app.MapWorkflowEndpoints();

app.MapGet("/health", async (DagforgeDbContext dbContext, CancellationToken cancellationToken) =>
    await dbContext.Database.CanConnectAsync(cancellationToken)
        ? Results.Ok(new { status = "ok", database = "reachable" })
        : Results.Problem("Database is unreachable.", statusCode: StatusCodes.Status503ServiceUnavailable));

if (builder.Configuration.GetValue("DAGFORGE_AUTO_MIGRATE", true))
{
    await ApplyMigrationsAsync(app);
}

app.Run();

// Applies pending EF Core migrations before the API starts serving traffic.
// Docker Compose starts PostgreSQL and the API at the same time; the
// healthcheck dependency already waits for pg_isready, but a few retries keep
// first-run container startup deterministic on slower machines.
static async Task ApplyMigrationsAsync(WebApplication app)
{
    const int maxAttempts = 10;
    var delay = TimeSpan.FromSeconds(3);

    for (var attempt = 1; ; attempt++)
    {
        try
        {
            await using var scope = app.Services.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<DagforgeDbContext>();
            await dbContext.Database.MigrateAsync();

            app.Logger.LogInformation("Database migrations are up to date.");
            return;
        }
        catch (Exception exception) when (attempt < maxAttempts)
        {
            app.Logger.LogWarning(
                exception,
                "Database migration attempt {Attempt}/{MaxAttempts} failed; retrying in {DelaySeconds} seconds.",
                attempt,
                maxAttempts,
                delay.TotalSeconds);

            await Task.Delay(delay);
        }
    }
}

/// <summary>Entry point marker used by integration tests.</summary>
public partial class Program;
