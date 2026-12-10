using ShipRight.Modules.Resources.Models;

namespace ShipRight.Modules.Resources;

public static class PipelineExecutor
{
    public static List<string> ValidateSteps(List<PipelineStep> steps)
    {
        var errors = new List<string>();
        var seenBuild = false;
        var seenPush = false;
        var seenDeploy = false;
        var buildIdx = -1;
        var pushIdx = -1;
        var deployIdx = -1;

        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];

            switch (step.Type)
            {
                case PipelineStepType.Build:
                    if (seenBuild)
                    {
                        errors.Add("Build step appears multiple times. Only one Build step is allowed.");
                        continue;
                    }
                    seenBuild = true;
                    buildIdx = i;
                    break;

                case PipelineStepType.Push:
                    if (seenPush)
                    {
                        errors.Add("Push step appears multiple times. Only one Push step is allowed.");
                        continue;
                    }
                    seenPush = true;
                    pushIdx = i;
                    break;

                case PipelineStepType.Deploy:
                    if (seenDeploy)
                    {
                        errors.Add("Deploy step appears multiple times. Only one Deploy step is allowed.");
                        continue;
                    }
                    seenDeploy = true;
                    deployIdx = i;
                    break;

                case PipelineStepType.Script:
                    errors.Add(ScriptsRemoved.Step(step.Label));
                    break;
            }
        }

        if (seenPush && seenBuild && pushIdx < buildIdx)
            errors.Add("Push step must come after Build step.");

        if (seenDeploy && seenPush && deployIdx < pushIdx)
            errors.Add("Deploy step must come after Push step.");

        if (seenDeploy && seenBuild && !seenPush && deployIdx < buildIdx)
            errors.Add("Deploy step must come after Build step.");

        return errors;
    }
}
