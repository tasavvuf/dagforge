using System.Security.Claims;

using Dagforge.Application.Workflows;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace Dagforge.Api.Hubs;

/// <summary>
/// SignalR hub for live workflow output.
/// </summary>
/// <remarks>
/// Clients join one group per workflow run. The gRPC <c>StreamLogs</c> handler
/// broadcasts to the same group, so a browser only receives the output of the
/// run it is watching. Joining a group is authorized: the run must belong to
/// the signed-in user.
/// </remarks>
[Authorize]
public sealed class ExecutionHub(WorkflowManagementService workflows) : Hub
{
    /// <summary>Returns the SignalR group name for a run.</summary>
    /// <param name="workflowRunId">Run identifier.</param>
    public static string RunGroup(Guid workflowRunId) => $"run:{workflowRunId:D}";

    /// <summary>Joins the caller to a workflow run's log group.</summary>
    /// <param name="workflowRunId">Run identifier (UUID string).</param>
    public async Task JoinRun(string workflowRunId)
    {
        var runId = ParseRunId(workflowRunId);

        var ownerId = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        var result = await workflows.GetRunAsync(runId, ownerId, Context.ConnectionAborted);
        if (result.IsFailure)
        {
            throw new HubException("Run not found.");
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, RunGroup(runId));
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
