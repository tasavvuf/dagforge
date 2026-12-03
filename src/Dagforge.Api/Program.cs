using Dagforge.Api.Grpc;
using Dagforge.Api.Hubs;
using Dagforge.Infrastructure;
using Dagforge.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

var configuredConnection = builder.Configuration.GetConnectionString("Dagforge")
    ?? builder.Configuration["DAGFORGE_CONNECTION"]
    ?? builder.Configuration["DATABASE_URL"]
    ?? throw new InvalidOperationException(
        "Set ConnectionStrings:Dagforge, DAGFORGE_CONNECTION, or DATABASE_URL.");

var connectionString = PostgresConnectionString.Normalize(configuredConnection);
builder.Services.AddDagforgeInfrastructure(connectionString);

builder.Services.AddSignalR();
builder.Services.AddGrpc(options =>
{
    options.EnableDetailedErrors = builder.Environment.IsDevelopment();
    options.MaxReceiveMessageSize = 4 * 1024 * 1024;
});
builder.Services.AddGrpcReflection();

var app = builder.Build();

app.MapGrpcService<OrchestratorGrpcService>();
app.MapGrpcReflectionService();
app.MapHub<ExecutionHub>("/hubs/executions");

app.MapGet("/", () => Results.Text(
    "Dagforge control plane. gRPC on :5051 (HTTP/2), SignalR on /hubs/executions (:5050)."));

app.MapGet("/health", async (DagforgeDbContext dbContext, CancellationToken cancellationToken) =>
    await dbContext.Database.CanConnectAsync(cancellationToken)
        ? Results.Ok(new { status = "ok", database = "reachable" })
        : Results.Problem("Database is unreachable.", statusCode: StatusCodes.Status503ServiceUnavailable));

app.Run();

/// <summary>Entry point marker used by integration tests.</summary>
public partial class Program;
