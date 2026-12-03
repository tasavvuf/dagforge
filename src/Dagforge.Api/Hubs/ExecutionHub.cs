using Microsoft.AspNetCore.SignalR;

namespace Dagforge.Api.Hubs;

/// <summary>
/// SignalR hub for live workflow output.
/// </summary>
/// <remarks>
/// Clients join one group per workflow run. The gRPC <c>StreamLogs</c> handler
/// broadcasts to the same group, so a browser only receives the output of the
/// run it is watching.
/// </remarks>
public sealed class ExecutionHub : Hub
{
    /// <summary>Returns the SignalR group name for a run.</summary>
    /// <param name="workflowRunId">Run identifier.</param>
    public static string RunGroup(Guid workflowRunId) => $"run:{workflowRunId:D}";

    /// <summary>Joins the caller to a workflow run's log group.</summary>
    /// <param name="workflowRunId">Run identifier (UUID string).</param>
    public Task JoinRun(string workflowRunId)
    {
        var runId = ParseRunId(workflowRunId);
        return Groups.AddToGroupAsync(Context.ConnectionId, RunGroup(runId));
    }

    /// <summary>Removes the caller from a workflow run's log group.</summary>
    /// <param name="workflowRunId">Run identifier (UUID string).</param>
    public Task LeaveRun(string workflowRunId)
    {
        var runId = ParseRunId(workflowRunId);
        return Groups.RemoveFromGroupAsync(Context.ConnectionId, RunGroup(runId));
    }

    private static Guid ParseRunId(string workflowRunId) =>
        Guid.TryParse(workflowRunId, out var runId)
            ? runId
            : throw new HubException($"'{workflowRunId}' is not a valid workflow run id.");
}
