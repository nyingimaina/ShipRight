using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Resources;
using ShipRight.Modules.Resources.Models;

namespace ShipRight.Tests.Modules.Security;

[TestClass]
public class ScriptExecutionRemovedTests
{
    [TestMethod]
    public void APipelineWithAScriptStep_CannotBeSaved()
    {
        var errors = PipelineExecutor.ValidateSteps(
            [new PipelineStep { Type = PipelineStepType.Script, ScriptResourceId = Guid.NewGuid(), Label = "Migrate" }]);

        StringAssert.Contains(errors.Single(), "Migrate");
        StringAssert.Contains(errors.Single(), "no longer runs scripts");
    }

    [TestMethod]
    public void NothingInShipRight_CanExecuteAScript() =>
        Assert.IsNull(typeof(PipelineExecutor).Assembly.GetType("ShipRight.Modules.Resources.ScriptExecutor"));
}
