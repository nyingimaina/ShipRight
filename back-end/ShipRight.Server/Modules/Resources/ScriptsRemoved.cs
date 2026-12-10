namespace ShipRight.Modules.Resources;

/// <summary>
/// ShipRight does not run user-written scripts. Saved scripts stay in the data store so nothing is lost, but nothing
/// executes them. These are the explanations shown where one used to run.
/// </summary>
public static class ScriptsRemoved
{
    public const string DeployMode =
        "ShipRight no longer runs scripts. This project still uses the script deploy mode: open the project settings " +
        "and choose GitCompose or EnvCompose, then deploy again.";

    public static string Step(string? label) =>
        $"ShipRight no longer runs scripts. Remove the script step '{label ?? "unnamed"}' from the pipeline, " +
        "and do that task another way before you run it again.";
}
