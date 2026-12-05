using Dagforge.Application.Dag;
using Dagforge.Domain.Workflows;
using Dagforge.Tests.Support;
using FluentAssertions;

namespace Dagforge.Tests.Application;

public sealed class DagValidationServiceTests
{
    private readonly DagValidationService _sut = new();

    [Fact]
    public void Validate_DiamondGraph_ReturnsReportWithDeterministicTopologicalOrder()
    {
        var definition = TestWorkflows.Diamond();

        var report = _sut.Validate(definition).AssertSuccess();

        report.NodeCount.Should().Be(4);
        report.EdgeCount.Should().Be(4);
        report.TopologicalTaskKeys.Should().Equal("build", "lint", "unit-tests", "publish");
        report.TopologicalOrder.Should().HaveCount(4);
    }

    [Fact]
    public void Validate_EmptyWorkflow_ReturnsEmptyWorkflowError()
    {
        var definition = TestWorkflows.CreateDefinition("empty");

        var error = _sut.Validate(definition).AssertFailure();

        error.Code.Should().Be("workflow.empty");
        error.Message.Should().Contain("empty");
    }

    [Fact]
    public void Validate_NullDefinition_ReturnsDefinitionRequired()
    {
        var error = _sut.Validate(null).AssertFailure();

        error.Code.Should().Be("dag.definition.required");
    }

    [Fact]
    public void Validate_DirectSelfLoop_ReturnsSelfLoopError()
    {
        var definition = TestWorkflows.CreateDefinition("self-loop");
        var jobId = Guid.CreateVersion7();
        var selfReferencing = JobDefinition.Rehydrate(
            jobId,
            definition.Id,
            "deploy",
            """{"command":"deploy"}""",
            maxRetries: 0,
            timeoutSeconds: 60,
            dependencyIds: [jobId]);

        definition.AddJob(selfReferencing).AssertSuccess();

        var error = _sut.Validate(definition).AssertFailure();

        error.Code.Should().Be("dag.self-loop");
        error.Message.Should().Contain("'deploy'").And.Contain("itself");
    }

    [Fact]
    public void Validate_MultiNodeCycle_ReturnsExactCyclePath()
    {
        var definition = TestWorkflows.CreateDefinition("cyclic");
        var fetch = definition.AddTask("fetch");
        definition.AddTask("build", "fetch");
        definition.AddTask("deploy", "build");
        fetch.AddDependency(definition.JobId("deploy")).AssertSuccess();

        var error = _sut.Validate(definition).AssertFailure();

        error.Code.Should().Be("dag.cycle");
        error.Message.Should().Be("Dependency cycle detected: build -> deploy -> fetch -> build.");
    }

    [Fact]
    public void TopologicalSort_MultiNodeCycle_ReturnsCycleError()
    {
        var definition = TestWorkflows.CreateDefinition("cyclic");
        var fetch = definition.AddTask("fetch");
        definition.AddTask("build", "fetch");
        definition.AddTask("deploy", "build");
        fetch.AddDependency(definition.JobId("deploy")).AssertSuccess();

        var error = _sut.TopologicalSort(definition).AssertFailure();

        error.Code.Should().Be("dag.cycle");
        error.Message.Should().Contain("build -> deploy -> fetch -> build");
    }

    [Fact]
    public void TryFindCycle_MultiNodeCycle_ReturnsClosingPath()
    {
        var definition = TestWorkflows.CreateDefinition("cyclic");
        var fetch = definition.AddTask("fetch");
        definition.AddTask("build", "fetch");
        definition.AddTask("deploy", "build");
        fetch.AddDependency(definition.JobId("deploy")).AssertSuccess();

        var found = _sut.TryFindCycle(definition, out var cycle);

        found.Should().BeTrue();
        cycle.Should().HaveCount(3);
        _sut.FormatCycle(definition, cycle)
            .Should().Be("build -> deploy -> fetch -> build");
    }

    [Fact]
    public void TryFindCycle_AcyclicGraph_ReturnsFalse()
    {
        var definition = TestWorkflows.Diamond();

        var found = _sut.TryFindCycle(definition, out var cycle);

        found.Should().BeFalse();
        cycle.Should().BeEmpty();
    }

    [Fact]
    public void Validate_UnknownDependency_ReturnsUnknownDependencyError()
    {
        var definition = TestWorkflows.CreateDefinition("dangling");
        var missingParentId = Guid.CreateVersion7();
        var orphan = JobDefinition.Rehydrate(
            Guid.CreateVersion7(),
            definition.Id,
            "deploy",
            """{"command":"deploy"}""",
            maxRetries: 0,
            timeoutSeconds: 60,
            dependencyIds: [missingParentId]);

        definition.AddJob(orphan).AssertSuccess();

        var error = _sut.Validate(definition).AssertFailure();

        error.Code.Should().Be("dag.unknown-dependency");
        error.Message.Should().Contain("'deploy'").And.Contain(missingParentId.ToString());
    }

    [Fact]
    public void Validate_DuplicateTaskKeys_ReturnsDuplicateTaskKeyError()
    {
        var definitionId = Guid.CreateVersion7();
        var first = JobDefinition.Rehydrate(
            Guid.CreateVersion7(), definitionId, "build", "{}", 0, 60, []);
        var second = JobDefinition.Rehydrate(
            Guid.CreateVersion7(), definitionId, "build", "{}", 0, 60, []);

        var corrupt = WorkflowDefinition.Rehydrate(
            definitionId, "corrupt", null, TestWorkflows.Now, null, [first, second]);

        var error = _sut.Validate(corrupt).AssertFailure();

        error.Code.Should().Be("dag.duplicate-task-key");
        error.Message.Should().Contain("'build'");
    }

    [Fact]
    public void Validate_InsertionOrderDoesNotAffectTopologicalOrder()
    {
        var definition = TestWorkflows.CreateDefinition("ordering");
        definition.AddTask("build");
        definition.AddTask("unit-tests", "build");
        definition.AddTask("lint", "build");
        definition.AddTask("publish", "lint", "unit-tests");

        var report = _sut.Validate(definition).AssertSuccess();

        report.TopologicalTaskKeys.Should().Equal("build", "lint", "unit-tests", "publish");
    }
}
