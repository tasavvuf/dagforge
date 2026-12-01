using Dagforge.Domain.Primitives;

namespace Dagforge.Domain.Workflows;

/// <summary>
/// Central catalog of domain error codes. Codes are part of the public contract
/// consumed by the API and the gRPC layer, so they are stable strings.
/// </summary>
public static class DomainErrors
{
    /// <summary>Errors raised while defining a workflow or a job.</summary>
    public static class Definition
    {
        public static Error NameRequired() =>
            Error.Validation("workflow.name.required", "Workflow name is required.");

        public static Error NameTooLong(int maxLength) =>
            Error.Validation("workflow.name.too-long", $"Workflow name must be at most {maxLength} characters.");

        public static Error CronTooLong(int maxLength) =>
            Error.Validation("workflow.cron.too-long", $"Cron schedule must be at most {maxLength} characters.");

        public static Error EmptyWorkflow(string workflowName) =>
            Error.Validation("workflow.empty", $"Workflow '{workflowName}' must contain at least one job.");

        public static Error WorkflowIdRequired() =>
            Error.Validation("job.workflow.required", "A job definition must belong to a workflow definition.");

        public static Error JobRequired() =>
            Error.Validation("job.required", "A job definition is required.");

        public static Error TaskKeyRequired() =>
            Error.Validation("job.task-key.required", "Job task key is required.");

        public static Error TaskKeyInvalid(string taskKey) =>
            Error.Validation(
                "job.task-key.invalid",
                $"Task key '{taskKey}' is invalid. Use 1-128 lowercase letters, digits, '.', '_' or '-', starting and ending with a letter or digit.");

        public static Error TaskKeyDuplicate(string taskKey) =>
            Error.Conflict("job.task-key.duplicate", $"A job with task key '{taskKey}' already exists in this workflow.");

        public static Error JobNotFound(Guid jobDefinitionId) =>
            Error.NotFound("job.not-found", $"Job definition '{jobDefinitionId}' was not found.");

        public static Error JobNotInWorkflow(Guid jobDefinitionId, Guid workflowDefinitionId) =>
            Error.Validation(
                "job.wrong-workflow",
                $"Job definition '{jobDefinitionId}' does not belong to workflow '{workflowDefinitionId}'.");

        public static Error JobBelongsToAnotherWorkflow() =>
            Error.Validation("job.wrong-workflow", "The job definition belongs to a different workflow.");

        public static Error PayloadRequired() =>
            Error.Validation("job.payload.required", "Command payload is required and must be a JSON object.");

        public static Error PayloadTooLarge(int maxLength) =>
            Error.Validation("job.payload.too-large", $"Command payload must be at most {maxLength} characters.");

        public static Error PayloadInvalid(string reason) =>
            Error.Validation("job.payload.invalid", $"Command payload must be a JSON object: {reason}");

        public static Error RetriesOutOfRange(int min, int max) =>
            Error.Validation("job.retries.out-of-range", $"MaxRetries must be between {min} and {max}.");

        public static Error TimeoutOutOfRange(int min, int max) =>
            Error.Validation("job.timeout.out-of-range", $"TimeoutSeconds must be between {min} and {max}.");

        public static Error SelfDependency(string taskKey) =>
            Error.Validation("job.dependency.self", $"Job '{taskKey}' cannot depend on itself (direct self-loop).");

        public static Error DependencyAlreadyExists(string taskKey, Guid parentJobDefinitionId) =>
            Error.Conflict(
                "job.dependency.duplicate",
                $"Job '{taskKey}' already depends on '{parentJobDefinitionId}'.");

        public static Error DependencyNotFound(string taskKey, string parentTaskKey) =>
            Error.Validation(
                "job.dependency.unknown",
                $"Job '{taskKey}' depends on unknown task key '{parentTaskKey}'.");

        public static Error DependencyInUse(Guid jobDefinitionId, string dependentTaskKey) =>
            Error.Conflict(
                "job.dependency.in-use",
                $"Job '{jobDefinitionId}' cannot be removed because '{dependentTaskKey}' still depends on it.");
    }

    /// <summary>Errors raised by job execution state transitions.</summary>
    public static class Execution
    {
        public static Error InvalidTransition(Guid executionId, JobExecutionStatus from, JobExecutionStatus to, string action) =>
            Error.Conflict(
                "execution.invalid-transition",
                $"Job execution '{executionId}' cannot '{action}' from '{from}' to '{to}'. " +
                $"Allowed transitions from '{from}': {AllowedTargets(from)}.");

        public static Error WorkerRequired() =>
            Error.Validation("execution.worker.required", "A non-empty worker id is required to lease a job.");

        public static Error WorkerTooLong(int maxLength) =>
            Error.Validation("execution.worker.too-long", $"Worker id must be at most {maxLength} characters.");

        public static Error LeaseDurationOutOfRange(int minSeconds, int maxSeconds) =>
            Error.Validation(
                "execution.lease.duration",
                $"Lease duration must be between {minSeconds} and {maxSeconds} seconds.");

        public static Error LeaseExpired(Guid executionId) =>
            Error.Conflict(
                "execution.lease.expired",
                $"Job execution '{executionId}' cannot start because its lease has expired; requeue it first.");

        public static Error LeaseNotOwned(Guid executionId, string workerId) =>
            Error.Conflict(
                "execution.lease.not-owner",
                $"Job execution '{executionId}' is not leased to worker '{workerId}'.");

        public static Error LeaseNotRenewable(Guid executionId, JobExecutionStatus status) =>
            Error.Conflict(
                "execution.lease.not-renewable",
                $"Job execution '{executionId}' is '{status}'; only leased or running jobs can renew a lease.");

        public static Error LogAfterCompletion(Guid executionId, JobExecutionStatus status) =>
            Error.Conflict(
                "execution.log.after-completion",
                $"Job execution '{executionId}' is '{status}' and no longer accepts logs.");

        public static Error FailureReasonRequired() =>
            Error.Validation("execution.failure.reason", "A failure reason is required.");

        public static Error SkipReasonRequired() =>
            Error.Validation("execution.skip.reason", "A skip reason is required.");

        public static Error LogChunkRequired() =>
            Error.Validation("execution.log.empty", "A log chunk cannot be empty.");

        public static Error LogLimitExceeded(int maxChars) =>
            Error.Conflict(
                "execution.log.limit",
                $"Appending this chunk would exceed the in-memory log limit of {maxChars} characters.");

        public static Error NotLeased(Guid executionId, JobExecutionStatus status) =>
            Error.Conflict(
                "execution.not-leased",
                $"Job execution '{executionId}' is '{status}' and therefore holds no lease.");

        private static string AllowedTargets(JobExecutionStatus status) => status switch
        {
            JobExecutionStatus.Blocked => "Ready, Skipped",
            JobExecutionStatus.Ready => "Leased, Skipped",
            JobExecutionStatus.Leased => "Running, Ready (requeue), Failed (lease exhausted)",
            JobExecutionStatus.Running => "Succeeded, Failed, Ready (retry)",
            JobExecutionStatus.Succeeded => "none (terminal)",
            JobExecutionStatus.Failed => "none (terminal)",
            JobExecutionStatus.Skipped => "none (terminal)",
            _ => "none",
        };
    }

    /// <summary>Errors raised by workflow run state transitions.</summary>
    public static class Run
    {
        public static Error InvalidTransition(Guid runId, WorkflowRunStatus from, WorkflowRunStatus to, string action) =>
            Error.Conflict(
                "run.invalid-transition",
                $"Workflow run '{runId}' cannot '{action}' from '{from}' to '{to}'.");

        public static Error DefinitionRequired() =>
            Error.Validation("run.definition.required", "A workflow run requires a workflow definition.");

        public static Error ExecutionMissing(Guid runId, Guid jobDefinitionId) =>
            Error.Unexpected(
                "run.execution.missing",
                $"Workflow run '{runId}' has no execution for job definition '{jobDefinitionId}'.");

        public static Error DuplicateExecution(Guid runId, Guid jobDefinitionId) =>
            Error.Unexpected(
                "run.execution.duplicate",
                $"Workflow run '{runId}' contains more than one execution for job definition '{jobDefinitionId}'.");
    }
}
