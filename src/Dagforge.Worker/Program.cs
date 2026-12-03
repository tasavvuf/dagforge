using Dagforge.Contracts;
using Dagforge.Worker;
using Dagforge.Worker.Execution;
using Grpc.Net.Client;
using Microsoft.Extensions.Options;

var builder = Host.CreateApplicationBuilder(args);

builder.Services
    .AddOptions<WorkerOptions>()
    .Bind(builder.Configuration.GetSection(WorkerOptions.SectionName))
    .ValidateOnStart();

builder.Services.AddSingleton<IValidateOptions<WorkerOptions>, WorkerOptionsValidator>();

builder.Services.PostConfigure<WorkerOptions>(options =>
{
    if (string.IsNullOrWhiteSpace(options.WorkerId))
    {
        options.WorkerId =
            $"{Environment.MachineName.ToLowerInvariant()}-{Guid.NewGuid().ToString("N")[..6]}";
    }
});

builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddSingleton(serviceProvider =>
{
    var options = serviceProvider.GetRequiredService<IOptions<WorkerOptions>>().Value;
    var handler = new SocketsHttpHandler
    {
        EnableMultipleHttp2Connections = true,
        KeepAlivePingDelay = TimeSpan.FromSeconds(30),
        KeepAlivePingTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
    };

    var channel = GrpcChannel.ForAddress(
        options.OrchestratorAddress,
        new GrpcChannelOptions { HttpHandler = handler });

    return new OrchestratorService.OrchestratorServiceClient(channel);
});

builder.Services.AddSingleton<JobExecutionRunner>();
builder.Services.AddHostedService<WorkerNodeService>();

var host = builder.Build();
await host.RunAsync();
