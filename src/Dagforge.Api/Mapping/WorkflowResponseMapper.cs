using System.Text.Json;
using Dagforge.Api.Contracts;
using Dagforge.Application.Workflows;
using Dagforge.Domain.Workflows;

namespace Dagforge.Api.Mapping;

/// <summary>
/// Translates transport DTOs into application drafts and domain aggregates
/// into response DTOs.
/// </summary>
public static class WorkflowResponseMapper
{
    /// <summary>Converts an HTTP request body into the application-layer draft.</summary>
    /// <param name="request">Validated request body (JSON shape only).</param>
    public static WorkflowDraft ToDraft(CreateWorkflowRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var jobs = (request.Jobs ?? [])
            .Select(job => new JobDraft(
                job.TaskKey,
                ResolvePayload(job.CommandPayload),
                job.MaxRetries,
                job.TimeoutSeconds,
                job.DependsOn ?? [],
                job.Id))
            .ToArray();

        return new WorkflowDraft(request.Name, request.CronSchedule, jobs);
    }

    /// <summary>Maps a definition to its compact list representation.</summary>
    /// <param name="definition">Persisted definition.</param>
    public static WorkflowSummaryResponse ToSummary(WorkflowDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);

        return new WorkflowSummaryResponse(
            definition.Id,
            definition.Name,
            definition.CronSchedule,
            definition.CreatedAt,
            definition.Jobs.Count);
    }

    /// <summary>Maps a run to its compact history representation.</summary>
    /// <param name="run">Run loaded with its executions.</param>
    public static RunSummaryResponse ToSummary(WorkflowRun run)
    {
        ArgumentNullException.ThrowIfNull(run);

        return new RunSummaryResponse(
            run.Id,
            run.WorkflowDefinitionId,
            run.Definition.Name,
            run.Status.ToString(),
            run.CreatedAt,
            run.StartedAt,
            run.CompletedAt,
            run.Executions.Count,
            run.Executions.Count(execution => execution.Status == JobExecutionStatus.Succeeded),
            run.Executions.Count(execution => execution.Status == JobExecutionStatus.Failed),
            run.Executions.Count(execution =>
                execution.Status is JobExecutionStatus.Leased or JobExecutionStatus.Running));
    }

    /// <summary>Maps a definition to its full representation.</summary>    /// <param name="definition">Persisted definition.</param>
    public static WorkflowResponse ToResponse(WorkflowDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);

        var taskKeys = definition.Jobs.ToDictionary(job => job.Id, job => job.TaskKey);

        var jobs = definition.Jobs
            .OrderBy(job => job.TaskKey, StringComparer.Ordinal)
            .Select(job => new JobResponse(
                job.Id,
                job.TaskKey,
                ParsePayload(job.CommandPayload),
                job.MaxRetries,
                job.TimeoutSeconds,
                job.DependencyIds
                    .Select(parentId => taskKeys.TryGetValue(parentId, out var key)
                        ? key
                        : parentId.ToString())
                    .OrderBy(key => key, StringComparer.Ordinal)
                    .ToArray()))
            .ToArray();

        return new WorkflowResponse(
            definition.Id,
            definition.Name,
            definition.CronSchedule,
            definition.CreatedAt,
            jobs);
    }

    /// <summary>Maps a run, its executions and its definition DAG to the dashboard payload.</summary>
    /// <param name="run">Run loaded with executions and definition jobs.</param>
    public static RunResponse ToResponse(WorkflowRun run)
    {
        ArgumentNullException.ThrowIfNull(run);

        var definition = run.Definition;
        var taskKeys = definition.Jobs.ToDictionary(job => job.Id, job => job.TaskKey);

        var nodes = run.Executions
            .Select(execution => new RunNodeResponse(
                execution.Id,
                execution.JobDefinitionId,
                taskKeys.TryGetValue(execution.JobDefinitionId, out var key)
                    ? key
                    : execution.JobDefinitionId.ToString(),
                execution.Status.ToString(),
                execution.AttemptCount,
                execution.MaxRetries,
                execution.AssignedWorkerId,
                execution.LeaseExpiresAt,
                execution.LastError,
                execution.StartedAt,
                execution.CompletedAt,
                execution.Logs))
            .OrderBy(node => node.TaskKey, StringComparer.Ordinal)
            .ToArray();

        var edges = definition.Jobs
            .SelectMany(child => child.DependencyIds.Select(parentId => new RunEdgeResponse(
                taskKeys.TryGetValue(parentId, out var parentKey)
                    ? parentKey
                    : parentId.ToString(),
                child.TaskKey)))
            .ToArray();

        var counts = new RunCountsResponse(
            Total: run.Executions.Count,
            Blocked: run.Executions.Count(execution => execution.Status == JobExecutionStatus.Blocked),
            Ready: run.Executions.Count(execution => execution.Status == JobExecutionStatus.Ready),
            Leased: run.Executions.Count(execution => execution.Status == JobExecutionStatus.Leased),
            Running: run.Executions.Count(execution => execution.Status == JobExecutionStatus.Running),
            Succeeded: run.Executions.Count(execution => execution.Status == JobExecutionStatus.Succeeded),
            Failed: run.Executions.Count(execution => execution.Status == JobExecutionStatus.Failed),
            Skipped: run.Executions.Count(execution => execution.Status == JobExecutionStatus.Skipped));

        return new RunResponse(
            run.Id,
            run.WorkflowDefinitionId,
            definition.Name,
            run.Status.ToString(),
            run.CreatedAt,
            run.StartedAt,
            run.CompletedAt,
            nodes,
            edges,
            counts);
    }

    private static string? ResolvePayload(JsonElement? payload)
    {
        if (payload is not { } value)
        {
            return null;
        }

        return value.ValueKind switch
        {
            // Convenience for curl users who send the payload as a JSON string.
            JsonValueKind.String => value.GetString(),
            _ => value.GetRawText(),
        };
    }

    private static JsonElement ParsePayload(string payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            // Persisted data should always be valid JSON because the domain
            // validates it. Keep the API resilient if the row was edited by hand.
            return JsonSerializer.SerializeToElement(new { raw = payload });
        }
    }
}
