using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Resources.Models;
using ShipRight.Modules.Projects;

namespace ShipRight.Tests.Modules.Resources;

[TestClass]
public class PipelineExecutorTests
{
    private static PipelineResource MakePipeline(List<PipelineStep>? steps = null) => new()
    {
        Name = "test pipeline",
        Steps = steps ?? [],
        Scope = PipelineScope.Global,
        CreatedAt = DateTime.UtcNow,
        ModifiedAt = DateTime.UtcNow,
    };


    private static PipelineStep BuildStep() => new()
    {
        Id = Guid.NewGuid(),
        Type = PipelineStepType.Build,
    };

    private static PipelineStep PushStep() => new()
    {
        Id = Guid.NewGuid(),
        Type = PipelineStepType.Push,
    };

    private static PipelineStep DeployStep(DeployMode mode = DeployMode.GitScript) => new()
    {
        Id = Guid.NewGuid(),
        Type = PipelineStepType.Deploy,
        DeployMode = mode,
    };

    [TestMethod]
    public void ValidateSteps_EmptyPipeline_IsValid()
    {
        var pipeline = MakePipeline([]);
        var errors = ShipRight.Modules.Resources.PipelineExecutor.ValidateSteps(pipeline.Steps);
        Assert.AreEqual(0, errors.Count);
    }

    [TestMethod]
    public void ValidateSteps_BuildOnly_IsValid()
    {
        var steps = new List<PipelineStep> { BuildStep() };
        var errors = ShipRight.Modules.Resources.PipelineExecutor.ValidateSteps(steps);
        Assert.AreEqual(0, errors.Count);
    }

    [TestMethod]
    public void ValidateSteps_PushBeforeBuild_ReturnsError()
    {
        var steps = new List<PipelineStep> { PushStep(), BuildStep() };
        var errors = ShipRight.Modules.Resources.PipelineExecutor.ValidateSteps(steps);
        Assert.IsTrue(errors.Count > 0);
        Assert.IsTrue(errors.Any(e => e.Contains("Push") && e.Contains("Build")));
    }

    [TestMethod]
    public void ValidateSteps_DeployBeforePush_ReturnsError()
    {
        var steps = new List<PipelineStep> { DeployStep(), PushStep() };
        var errors = ShipRight.Modules.Resources.PipelineExecutor.ValidateSteps(steps);
        Assert.IsTrue(errors.Count > 0);
        Assert.IsTrue(errors.Any(e => e.Contains("Deploy") && e.Contains("Push")));
    }

    [TestMethod]
    public void ValidateSteps_DeployBeforeBuild_ReturnsError()
    {
        var steps = new List<PipelineStep> { DeployStep(), BuildStep() };
        var errors = ShipRight.Modules.Resources.PipelineExecutor.ValidateSteps(steps);
        Assert.IsTrue(errors.Count > 0);
    }

    [TestMethod]
    public void ValidateSteps_CorrectOrder_IsValid()
    {
        var steps = new List<PipelineStep> { BuildStep(), PushStep(), DeployStep() };
        var errors = ShipRight.Modules.Resources.PipelineExecutor.ValidateSteps(steps);
        Assert.AreEqual(0, errors.Count);
    }

    [TestMethod]
    public void ValidateSteps_DuplicateBuild_ReturnsError()
    {
        var steps = new List<PipelineStep> { BuildStep(), BuildStep() };
        var errors = ShipRight.Modules.Resources.PipelineExecutor.ValidateSteps(steps);
        Assert.IsTrue(errors.Count > 0);
        Assert.IsTrue(errors.Any(e => e.Contains("Build") && e.Contains("multiple")));
    }

    [TestMethod]
    public void ValidateSteps_DuplicatePush_ReturnsError()
    {
        var steps = new List<PipelineStep> { PushStep(), PushStep() };
        var errors = ShipRight.Modules.Resources.PipelineExecutor.ValidateSteps(steps);
        Assert.IsTrue(errors.Count > 0);
        Assert.IsTrue(errors.Any(e => e.Contains("Push") && e.Contains("multiple")));
    }

    [TestMethod]
    public void ValidateSteps_DuplicateDeploy_ReturnsError()
    {
        var steps = new List<PipelineStep> { DeployStep(), DeployStep() };
        var errors = ShipRight.Modules.Resources.PipelineExecutor.ValidateSteps(steps);
        Assert.IsTrue(errors.Count > 0);
        Assert.IsTrue(errors.Any(e => e.Contains("Deploy") && e.Contains("multiple")));
    }
}
