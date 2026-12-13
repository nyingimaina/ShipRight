using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Builds;
using ShipRight.Shared.Events;

namespace ShipRight.Tests.Modules.Builds;

[TestClass]
public class PipelineContextTests
{
    [TestMethod]
    public async Task EmitLogAsync_5000Lines_CompletesInUnder2Seconds()
    {
        var record = new BuildRecord();
        var bus = new BuildEventBus();
        bus.Register(record.Id);
        var ctx = new PipelineContext(record, bus);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 5_000; i++)
            await ctx.EmitLogAsync($"log line {i}");
        sw.Stop();

        Assert.IsTrue(sw.ElapsedMilliseconds < 2_000,
            $"Expected < 2s, got {sw.ElapsedMilliseconds}ms — likely O(n²) string allocation");

        var output = record.GetLogOutput();
        Assert.IsTrue(output.Contains("log line 4999"), "Last line must be present");
        Assert.IsTrue(output.Contains("log line 0"), "First line must be present");
    }

    [TestMethod]
    public async Task EmitLogAsync_Lines_AreOrderedCorrectly()
    {
        var record = new BuildRecord();
        var bus = new BuildEventBus();
        bus.Register(record.Id);
        var ctx = new PipelineContext(record, bus);

        await ctx.EmitLogAsync("first");
        await ctx.EmitLogAsync("second");
        await ctx.EmitLogAsync("third");

        var output = record.GetLogOutput();
        var idx1 = output.IndexOf("first", StringComparison.Ordinal);
        var idx2 = output.IndexOf("second", StringComparison.Ordinal);
        var idx3 = output.IndexOf("third", StringComparison.Ordinal);

        Assert.IsTrue(idx1 < idx2, "first must appear before second");
        Assert.IsTrue(idx2 < idx3, "second must appear before third");
    }

    [TestMethod]
    public async Task BuildRecord_GetLogOutput_ReturnsAllAppendedLines()
    {
        var record = new BuildRecord();
        record.AppendLogLine("alpha");
        record.AppendLogLine("beta");
        record.AppendLogLine("gamma");

        var output = record.GetLogOutput();
        StringAssert.Contains(output, "alpha");
        StringAssert.Contains(output, "beta");
        StringAssert.Contains(output, "gamma");
    }

    [TestMethod]
    public async Task EmitLogAsync_WithAStore_SavesTheRunningBuildBeforeItFinishes()
    {
        var record = new BuildRecord();
        var bus = new BuildEventBus();
        bus.Register(record.Id);
        var store = new RecordingStore();
        var ctx = new PipelineContext(record, bus, store);

        for (var i = 0; i < 20; i++) await ctx.EmitLogAsync($"line {i}");

        Assert.IsTrue(store.Saves > 0, "the running build is saved while it runs, not only at the end");
        StringAssert.Contains(store.Last!.GetLogOutput(), "line 19");
    }

    [TestMethod]
    public async Task StepStarted_WithAStore_IsSavedImmediately()
    {
        var record = new BuildRecord();
        var bus = new BuildEventBus();
        bus.Register(record.Id);
        var store = new RecordingStore();
        var ctx = new PipelineContext(record, bus, store);

        await ctx.StepStartedAsync(1, "Building");

        Assert.IsTrue(store.Saves > 0);
        Assert.AreEqual("Building", store.Last!.CurrentStepName);
    }

    private sealed class RecordingStore : IBuildStore
    {
        public int Saves { get; private set; }
        public BuildRecord? Last { get; private set; }
        public int Count => 0;
        public Task SaveAsync(BuildRecord record) { Saves++; Last = record; return Task.CompletedTask; }
        public Task<BuildRecord?> GetByIdAsync(string id) => Task.FromResult<BuildRecord?>(Last);
        public Task<List<BuildRecord>> QueryAsync(string? projectId, string? status, DateTime? from, DateTime? to, string? gitTag, int page, int pageSize) =>
            Task.FromResult(new List<BuildRecord>());
        public Task<int> CountQueryAsync(string? projectId, string? status, DateTime? from, DateTime? to, string? gitTag) =>
            Task.FromResult(0);
        public Task MarkInterruptedAsync() => Task.CompletedTask;
    }

    [TestMethod]
    public void BuildRecord_LogOutput_RoundTripPreservesContent()
    {
        var record = new BuildRecord();
        record.AppendLogLine("line one");
        record.AppendLogLine("line two");

        // Simulate JSON serialization round-trip via the property setter
        var serialized = record.GetLogOutput();
        var restored = new BuildRecord();
        restored.LogOutput = serialized;

        Assert.AreEqual(record.GetLogOutput(), restored.GetLogOutput());
    }

    [TestMethod]
    public void BuildRecord_LogOutput_EmptyByDefault()
    {
        var record = new BuildRecord();
        Assert.AreEqual(string.Empty, record.GetLogOutput());
        Assert.AreEqual(string.Empty, record.LogOutput);
    }
}
