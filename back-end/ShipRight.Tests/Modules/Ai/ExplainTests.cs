using System.Text.Json;
using Hakiri.Ai;using Hakiri.Ai.Scripted;
using Hakiri.Toolkit;
using Microsoft.AspNetCore.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Ai;
using ShipRight.Modules.Builds;

namespace ShipRight.Tests.Modules.Ai;

// The "explain this failure" helper is read-only: it may only send a redacted tail of a failed build's log and
// return words. These tests pin the guards, the redaction, the truncation and the error mapping.
[TestClass]
public class ExplainTests
{
    // ── Settings ─────────────────────────────────────────────────────────────

    [DataTestMethod]
    [DataRow(null, false)]
    [DataRow("", false)]
    [DataRow("off", false)]
    [DataRow("maybe", false)]
    [DataRow("on", true)]
    [DataRow("ON", true)]
    [DataRow("true", true)]
    [DataRow("1", true)]
    [DataRow("yes", true)]
    public void Explain_IsOffUnlessExplicitlyOn(string? value, bool expected)
    {
        Assert.AreEqual(expected, new ExplainSettings(value).IsEnabled);
    }

    // ── Redaction ────────────────────────────────────────────────────────────

    [DataTestMethod]
    [DataRow("token ghp_abcdefghijklmnopqrstuvwxyz0123456789 here")]
    [DataRow("pat github_pat_11ABCDEFG0123456789_abcdefghijklmnopqrstuvwxyz0123456789")]
    [DataRow("key AKIAABCDEFGHIJKLMNOP done")]
    [DataRow("Authorization: Bearer abc.def.ghi")]
    [DataRow("password=hunter2")]
    [DataRow("DB_CONNECTION=Server=db;User Id=shipright;Password=swordfish;")]
    [DataRow("mail me at person@example.com please")]
    public void Secrets_DoNotSurviveRedaction(string input)
    {
        var output = LogRedactor.Redact(input);

        Assert.IsFalse(output.Contains("ghp_"));
        Assert.IsFalse(output.Contains("github_pat_"));
        Assert.IsFalse(output.Contains("AKIA"));
        Assert.IsFalse(output.Contains("abc.def.ghi"));
        Assert.IsFalse(output.Contains("hunter2"));
        Assert.IsFalse(output.Contains("swordfish"));
        Assert.IsFalse(output.Contains("person@example.com"));
        StringAssert.Contains(output, "[redacted");
    }

    [TestMethod]
    public void APrivateKeyBlock_IsRemovedWhole()
    {
        var input = "before\n-----BEGIN OPENSSH PRIVATE KEY-----\nAAAA\nBBBB\n-----END OPENSSH PRIVATE KEY-----\nafter";

        var output = LogRedactor.Redact(input);

        StringAssert.Contains(output, "[redacted private key]");
        Assert.IsFalse(output.Contains("AAAA"));
        StringAssert.Contains(output, "after");
    }

    [TestMethod]
    public void AnOrdinaryLog_IsLeftAlone()
    {
        const string log = "Step 3 failed: docker compose build exited 1.\nSee https://docs.docker.com for help.";

        Assert.AreEqual(log, LogRedactor.Redact(log));
    }

    // ── Prompt ───────────────────────────────────────────────────────────────

    [TestMethod]
    public void ThePrompt_CarriesTheProjectStatusAndTailOnly()
    {
        var log = new string('x', FailurePrompt.MaxLogChars + 500) + "THE-END";

        var prompt = FailurePrompt.Build("hello", "DeployFailed", "Deploy", log);

        StringAssert.Contains(prompt, "hello");
        StringAssert.Contains(prompt, "DeployFailed");
        StringAssert.Contains(prompt, "THE-END");
        StringAssert.Contains(prompt, "three short sentences");
        Assert.IsTrue(prompt.Length < FailurePrompt.MaxLogChars + 1_000, $"{prompt.Length} characters");
    }

    [TestMethod]
    public void AShortLog_IsNotTruncated()
    {
        var prompt = FailurePrompt.Build("hello", "BuildFailed", null, "short log");

        StringAssert.Contains(prompt, "short log");
        Assert.IsFalse(prompt.Contains("\u2026"), "the log was not truncated");
    }

    // ── The handler ──────────────────────────────────────────────────────────

    private sealed class FakeStore(BuildRecord? record) : IBuildStore
    {
        public int Count => record is null ? 0 : 1;
        public Task SaveAsync(BuildRecord value) => Task.CompletedTask;
        public Task<BuildRecord?> GetByIdAsync(string id) => Task.FromResult(record);
        public Task<List<BuildRecord>> QueryAsync(string? projectId, string? status, DateTime? from, DateTime? to, string? gitTag, int page, int pageSize)
            => Task.FromResult(new List<BuildRecord>());
        public Task<int> CountQueryAsync(string? projectId, string? status, DateTime? from, DateTime? to, string? gitTag) => Task.FromResult(0);
        public Task MarkInterruptedAsync() => Task.CompletedTask;
    }

    private sealed class CapturingExplainer : IBuildExplainer
    {
        public string? Prompt { get; private set; }
        public Exception? Throw { get; init; }

        public Task<BuildExplanation> ExplainAsync(string prompt, CancellationToken ct)
        {
            Prompt = prompt;
            if (Throw is not null) throw Throw;
            return Task.FromResult(new BuildExplanation("It failed because the image did not build.", "test-model"));
        }
    }

    private static BuildRecord Failed(string log) => new()
    {
        Id = "b1", ProjectName = "hello", Status = BuildStatus.DeployFailed, FailedStep = "Deploy", LogOutput = log,
    };

    private static (int Status, string Body) Inspect(IResult result)
    {
        var status = result as IStatusCodeHttpResult;
        var value = result as IValueHttpResult;
        return (status?.StatusCode ?? 0, value is null ? string.Empty : JsonSerializer.Serialize(value.Value));
    }

    [TestMethod]
    public async Task Off_RefusesBeforeTouchingTheStore()
    {
        var explainer = new CapturingExplainer();
        var result = await BuildRouter.HandleExplainAsync("b1", new FakeStore(Failed("boom")),
            new ExplainSettings(null), explainer, default);

        var (status, body) = Inspect(result);
        Assert.AreEqual(StatusCodes.Status409Conflict, status);
        StringAssert.Contains(body, "explanations are off");
        Assert.IsNull(explainer.Prompt, "no model call is made");
    }

    [TestMethod]
    public async Task AnUnknownBuild_IsNotFound()
    {
        var result = await BuildRouter.HandleExplainAsync("missing", new FakeStore(null),
            new ExplainSettings("on"), new CapturingExplainer(), default);

        Assert.AreEqual(StatusCodes.Status404NotFound, Inspect(result).Status);
    }

    [TestMethod]
    public async Task ADeployedBuild_IsNotExplained()
    {
        var record = Failed("fine");
        record.Status = BuildStatus.Deployed;

        var result = await BuildRouter.HandleExplainAsync("b1", new FakeStore(record),
            new ExplainSettings("on"), new CapturingExplainer(), default);

        Assert.AreEqual(StatusCodes.Status400BadRequest, Inspect(result).Status);
    }

    [TestMethod]
    public async Task AFailedBuild_ReturnsWords_AndSendsOnlyTheRedactedTail()
    {
        var secret = "ghp_abcdefghijklmnopqrstuvwxyz0123456789";
        var explainer = new CapturingExplainer();

        var result = await BuildRouter.HandleExplainAsync("b1", new FakeStore(Failed($"clone failed with {secret}")),
            new ExplainSettings("on"), explainer, default);

        var (status, body) = Inspect(result);
        Assert.AreEqual(StatusCodes.Status200OK, status);
        StringAssert.Contains(body, "It failed because the image did not build.");
        StringAssert.Contains(body, "test-model");
        Assert.IsNotNull(explainer.Prompt);
        Assert.IsFalse(explainer.Prompt!.Contains(secret));
        StringAssert.Contains(explainer.Prompt!, "clone failed with");
    }

    [TestMethod]
    public async Task AFailingHelper_IsAPlainGatewayError()
    {
        var explainer = new CapturingExplainer { Throw = new InvalidOperationException("No AI tool is ready.") };

        var result = await BuildRouter.HandleExplainAsync("b1", new FakeStore(Failed("boom")),
            new ExplainSettings("on"), explainer, default);

        var (status, body) = Inspect(result);
        Assert.AreEqual(StatusCodes.Status502BadGateway, status);
        StringAssert.Contains(body, "No AI tool is ready.");
    }

    // ── The Hakiri library explainer ─────────────────────────────────────────

    private sealed class FailingRuntime(AiErrorCode code) : IAiRuntime
    {
        public string Id => "failing";
        public AiRuntimeCapabilities Capabilities { get; } = new();

        public Task<AiResult> RunAsync(AiTask task, CancellationToken ct = default) =>
            Task.FromException<AiResult>(new AiException(code, "provider said no"));

        public async IAsyncEnumerable<AiEvent> StreamAsync(AiTask task, CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    private static HakiriSetupResult Ready(IAiRuntime runtime)
    {
        var status = new ToolStatus(new ToolDescriptor { Id = "scripted", Title = "Scripted", Summary = "test" },
            true, "scripted", "1.0", ToolAuthState.SignedIn, "ready", []);
        return new HakiriSetupResult([status], status, new HakiriClient(runtime, status), [], "Using Scripted");
    }

    [TestMethod]
    public async Task Hakiri_ReturnsTheAnswerText()
    {
        var explainer = new HakiriLibraryExplainer((_, _) =>
            Task.FromResult(Ready(new ScriptedRuntime([AiResult.Ok("It failed because the image did not build.")]))));

        var result = await explainer.ExplainAsync("prompt", default);

        Assert.AreEqual("It failed because the image did not build.", result.Text);
    }

    [TestMethod]
    public async Task Hakiri_WhenNothingIsReady_SaysWhatIsMissing()
    {
        var setup = new HakiriSetupResult([], null, null, [], "Found nothing ready. Install and sign in to a tool.");
        var explainer = new HakiriLibraryExplainer((_, _) => Task.FromResult(setup));

        var error = await Assert.ThrowsExceptionAsync<InvalidOperationException>(
            () => explainer.ExplainAsync("prompt", default));

        StringAssert.Contains(error.Message, "Found nothing ready");
    }

    [TestMethod]
    public async Task Hakiri_AProviderRefusal_IsPlainLanguage()
    {
        var explainer = new HakiriLibraryExplainer((_, _) =>
            Task.FromResult(Ready(new FailingRuntime(AiErrorCode.Unauthorized))));

        var error = await Assert.ThrowsExceptionAsync<InvalidOperationException>(
            () => explainer.ExplainAsync("prompt", default));

        StringAssert.Contains(error.Message, "Sign in to it again");
    }

    // ── The AI layer can never break the app ─────────────────────────────────

    private sealed class SlowExplainer(TimeSpan delay) : IBuildExplainer
    {
        public async Task<BuildExplanation> ExplainAsync(string prompt, CancellationToken ct)
        {
            await Task.Delay(delay, ct);
            return new BuildExplanation("too late", null);
        }
    }

    private sealed class BrokenExplainer : IBuildExplainer
    {
        public Task<BuildExplanation> ExplainAsync(string prompt, CancellationToken ct) =>
            throw new BadImageFormatException("the assembly is corrupt");
    }

    [TestMethod]
    public async Task AMissingOrBrokenAssembly_IsAPlainMessage_NotACrash()
    {
        var explainer = new SafeBuildExplainer(() => throw new FileNotFoundException("Hakiri.dll"));

        var error = await Assert.ThrowsExceptionAsync<InvalidOperationException>(
            () => explainer.ExplainAsync("prompt", default));

        StringAssert.Contains(error.Message, "unavailable in this build");
        StringAssert.Contains(error.Message, "deploys are unaffected");
    }

    [TestMethod]
    public async Task AnUnexpectedFailure_IsAPlainMessage()
    {
        var explainer = new SafeBuildExplainer(() => new BrokenExplainer());

        var error = await Assert.ThrowsExceptionAsync<InvalidOperationException>(
            () => explainer.ExplainAsync("prompt", default));

        StringAssert.Contains(error.Message, "keeps working");
    }

    [TestMethod]
    public async Task AHungHelper_IsCutOff()
    {
        var explainer = new SafeBuildExplainer(() => new SlowExplainer(TimeSpan.FromSeconds(5)), TimeSpan.FromMilliseconds(50));

        var error = await Assert.ThrowsExceptionAsync<InvalidOperationException>(
            () => explainer.ExplainAsync("prompt", default));

        StringAssert.Contains(error.Message, "did not answer in time");
    }

    [TestMethod]
    public async Task AWorkingHelper_IsPassedThroughUnchanged()
    {
        var explainer = new SafeBuildExplainer(() => new CapturingExplainer());

        var result = await explainer.ExplainAsync("prompt", default);

        Assert.AreEqual("It failed because the image did not build.", result.Text);
    }

    [TestMethod]
    public async Task AGenericFailureFromTheExplainer_IsAGatewayError()
    {
        var result = await BuildRouter.HandleExplainAsync("b1", new FakeStore(Failed("boom")),
            new ExplainSettings("on"), new BrokenExplainer(), default);

        Assert.AreEqual(StatusCodes.Status502BadGateway, Inspect(result).Status);
    }

    // ── A stored key beats detection ─────────────────────────────────────────

    private static AiKeyMetadata Stored() => new(
        "k1", "c1", ShipRight.Modules.Platform.FlagScope.Company, "c1", "openai-compatible", "company key",
        "https://api.openai.com/v1", "gpt-4o-mini", "…cdef", DateTime.UtcNow, null, null, false);

    [TestMethod]
    public async Task AStoredKey_IsUsedBeforeDetection()
    {
        var explainer = new HakiriLibraryExplainer(
            (_, _) => throw new InvalidOperationException("detection must not run"),
            _ => Task.FromResult<ResolvedAiKey?>(new ResolvedAiKey(Stored(), "sk-test")),
            _ => new ScriptedRuntime([AiResult.Ok("It failed because the stored key works.")]));

        var result = await explainer.ExplainAsync("prompt", default);

        Assert.AreEqual("It failed because the stored key works.", result.Text);
        Assert.AreEqual("gpt-4o-mini", result.Tool);
    }

    [TestMethod]
    public async Task WithoutAStoredKey_DetectionIsUsed()
    {
        var explainer = new HakiriLibraryExplainer(
            (_, _) => Task.FromResult(Ready(new ScriptedRuntime([AiResult.Ok("detected answer")]))),
            _ => Task.FromResult<ResolvedAiKey?>(null),
            null);

        var result = await explainer.ExplainAsync("prompt", default);

        Assert.AreEqual("detected answer", result.Text);
    }
}
