using ShipRight.Shared.Events;

namespace ShipRight.Modules.Builds;

public class PipelineContext
{
    private readonly BuildEventBus _bus;
    private readonly IBuildStore? _store;
    private DateTime _lastPersistedAt = DateTime.MinValue;
    private int _unpersisted;
    private DateTime _stepStartedAt;
    public BuildRecord Record { get; }

    public PipelineContext(BuildRecord record, BuildEventBus bus, IBuildStore? store = null)
    {
        Record = record;
        _bus = bus;
        _store = store;
    }

    public async Task EmitLogAsync(string line, string source = "shipright")
    {
        Record.AppendLogLine(line);
        await _bus.EmitAsync(Record.Id, "LogLine", new
        {
            buildId = Record.Id, source, line, timestamp = DateTime.UtcNow
        });
        await PersistIfDueAsync();
    }

    /// <summary>
    /// Saves the record while it runs, not only at the end, so a person who reloads the page - or a second tab - can
    /// read the status and log of a deploy that is still going. Throttled: at most once every two seconds or every
    /// twenty lines, and never allowed to stop the deploy if the store is briefly unavailable.
    /// </summary>
    private async Task PersistIfDueAsync()
    {
        if (_store is null) return;
        _unpersisted++;
        var now = DateTime.UtcNow;
        if (_unpersisted < 20 && now - _lastPersistedAt < TimeSpan.FromSeconds(2)) return;
        _unpersisted = 0;
        _lastPersistedAt = now;
        await PersistNowAsync();
    }

    private async Task PersistNowAsync()
    {
        if (_store is null) return;
        try { await _store.SaveAsync(Record); }
        catch (Exception ex) { Serilog.Log.Debug(ex, "Could not persist the running build {BuildId}; the deploy continues.", Record.Id); }
    }

    public async Task StepStartedAsync(int stepNumber, string stepName)
    {
        _stepStartedAt = DateTime.UtcNow;
        Record.CurrentStepNumber = stepNumber;
        Record.CurrentStepName = stepName;
        await _bus.EmitAsync(Record.Id, "StepStarted", new
        {
            buildId = Record.Id, stepNumber, stepName
        });
        await EmitLogAsync($"[Step {stepNumber}] {stepName} started");
        await PersistNowAsync();
    }

    public async Task StepCompletedAsync(int stepNumber, string stepName, bool success = true)
    {
        Record.StepDurations[stepName] = (int)(DateTime.UtcNow - _stepStartedAt).TotalSeconds;
        if (success) Record.SucceededSteps.Add(stepName);
        await _bus.EmitAsync(Record.Id, "StepCompleted", new
        {
            buildId = Record.Id, stepNumber, stepName, success
        });
        await PersistNowAsync();
    }

    public async Task PauseAsync(string reason, string prompt, string[] options,
        object? fields = null, string[]? checkboxes = null)
    {
        Record.Status = BuildStatus.Paused;
        await _bus.EmitAsync(Record.Id, "PauseRequested", new
        {
            buildId = Record.Id, reason, prompt, options, fields, checkboxes
        });
    }

    public async Task ServiceBuildProgressAsync(int current, int total, string serviceName)
    {
        await _bus.EmitAsync(Record.Id, "ServiceBuildProgress", new
        {
            buildId = Record.Id,
            current,
            total,
            serviceName
        });
    }

    public async Task BuildCompletedAsync()
    {
        await _bus.EmitAsync(Record.Id, "BuildCompleted", new
        {
            buildId = Record.Id,
            status = Record.Status.ToString(),
            gitTag = Record.GitTag
        });
        _bus.Complete(Record.Id);
    }

    public async Task PushCompletedAsync()
    {
        await _bus.EmitAsync(Record.Id, "PushCompleted", new
        {
            buildId = Record.Id, status = Record.Status.ToString()
        });
        _bus.Complete(Record.Id);
    }

    public async Task DeployCompletedAsync()
    {
        await _bus.EmitAsync(Record.Id, "DeployCompleted", new
        {
            buildId = Record.Id, status = Record.Status.ToString()
        });
        _bus.Complete(Record.Id);
    }
}
