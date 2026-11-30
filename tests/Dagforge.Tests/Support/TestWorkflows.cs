using Dagforge.Domain.Workflows;
using FluentAssertions;

namespace Dagforge.Tests.Support;

/// <summary>Small builders for readable arrange sections.</summary>
internal static class TestWorkflows
{
    /// <summary>Deterministic clock used across the suite.</summary>
    public static readonly DateTimeOffset Now = new(2026, 1, 15, 9, 30, 0, TimeSpan.Zero);

    public static readonly TimeSpan DefaultLease = TimeSpan.FromMinutes(5);

    public static WorkflowDefinition CreateDefinition(string name = "pipeline", string? cron = null) =>
        WorkflowDefinition.Create(name, cron, Now).AssertSuccess();

    /// <summary>
    /// Adds a job with a trivial JSON payload and zero retries.
    /// </summary>
    public static JobDefinition AddTask(
        this WorkflowDefinition definition,
        string taskKey,
        params string[] dependsOnTaskKeys) =>
        definition.AddJob(
            taskKey,
            """{"command":"echo ok"}""",
            maxRetries: 0,
            timeoutSeconds: 60,
            dependsOnTaskKeys).AssertSuccess();

    /// <summary>Adds a job with an explicit retry budget.</summary>
    public static JobDefinition AddTaskWithRetries(
        this WorkflowDefinition definition,
        string taskKey,
        int maxRetries,
        params string[] dependsOnTaskKeys) =>
        definition.AddJob(
            taskKey,
            """{"command":"echo ok"}""",
            maxRetries,
            timeoutSeconds: 60,
            dependsOnTaskKeys).AssertSuccess();

    public static WorkflowRun CreateStartedRun(this WorkflowDefinition definition)
    {
        var run = WorkflowRun.Create(definition, Now).AssertSuccess();
        run.Start(Now).AssertSuccess();
        return run;
    }

    /// <summary>
    /// Diamond DAG: build -&gt; lint, build -&gt; unit-tests, {lint, unit-tests} -&gt; publish.
    /// </summary>
    public static WorkflowDefinition Diamond()
    {
        var definition = CreateDefinition("diamond");
        definition.AddTask("build");
        definition.AddTask("lint", "build");
        definition.AddTask("unit-tests", "build");
        definition.AddTask("publish", "lint", "unit-tests");
        return definition;
    }

    public static Guid JobId(this WorkflowDefinition definition, string taskKey)
    {
        var job = definition.FindJobByTaskKey(taskKey);
        job.Should().NotBeNull($"job '{taskKey}' must exist in the definition");
        return job!.Id;
    }

    public static JobExecution ExecutionFor(this WorkflowRun run, string taskKey)
    {
        var definition = run.Definition;
        var job = definition.FindJobByTaskKey(taskKey);
        job.Should().NotBeNull($"job '{taskKey}' must exist in the definition");

        var execution = run.FindExecution(job!.Id);
        execution.Should().NotBeNull($"run must contain an execution for '{taskKey}'");
        return execution!;
    }

    public static JobExecutionStatus StatusOf(this WorkflowRun run, string taskKey) =>
        run.ExecutionFor(taskKey).Status;

    public static void Succeed(this WorkflowRun run, string taskKey)
    {
        var execution = run.ExecutionFor(taskKey);
        if (execution.Status == JobExecutionStatus.Blocked)
        {
            execution.MarkReady().AssertSuccess();
        }

        execution.Lease("worker-1", Now, DefaultLease).AssertSuccess();
        execution.Start(Now).AssertSuccess();
        execution.Complete(Now).AssertSuccess();
        execution.Status.Should().Be(JobExecutionStatus.Succeeded);
    }

    public static void Fail(this WorkflowRun run, string taskKey, string reason = "boom")
    {
        var execution = run.ExecutionFor(taskKey);
        if (execution.Status == JobExecutionStatus.Blocked)
        {
            execution.MarkReady().AssertSuccess();
        }

        execution.Lease("worker-1", Now, DefaultLease).AssertSuccess();
        execution.Start(Now).AssertSuccess();
        execution.Fail(reason, Now).AssertSuccess();
    }
}
