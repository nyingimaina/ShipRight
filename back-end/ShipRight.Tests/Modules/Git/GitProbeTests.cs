using System.Net;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Git;

namespace ShipRight.Tests.Modules.Git;

// The probe answers "is this a git repository, and can the token see it?" for hosts ShipRight has no provider for,
// with one read-only request to git's smart-HTTP discovery endpoint. These tests pin the outcome mapping.
[TestClass]
public class GitProbeTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            LastRequest = request;
            return Task.FromResult(respond(request));
        }
    }

    private static (GitProbe Probe, Handler Handler) Create(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new Handler(respond);
        return (new GitProbe(new HttpClient(handler)), handler);
    }

    private static HttpResponseMessage GitAdvertisement() => new(HttpStatusCode.OK)
    {
        Content = new StringContent("# service=git-upload-pack\n", Encoding.ASCII,
            "application/x-git-upload-pack-advertisement"),
    };

    [TestMethod]
    public async Task ARepositoryAnswersAtTheDiscoveryEndpoint()
    {
        var (probe, handler) = Create(_ => GitAdvertisement());

        var result = await probe.ProbeAsync("https://gitlab.com/acme/shop", null);

        Assert.AreEqual(GitProbeOutcome.Reachable, result.Outcome);
        Assert.AreEqual("gitlab.com", result.Host);
        Assert.AreEqual("https://gitlab.com/acme/shop/info/refs?service=git-upload-pack",
            handler.LastRequest!.RequestUri!.ToString());
    }

    [TestMethod]
    public async Task ARepositoryThatDoesNotNameItsContentTypeIsStillRecognised()
    {
        var (probe, _) = Create(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("# service=git-upload-pack\n", Encoding.ASCII),
        });

        Assert.AreEqual(GitProbeOutcome.Reachable, (await probe.ProbeAsync("https://git.example.test/a/b", null)).Outcome);
    }

    [TestMethod]
    public async Task TheTokenIsSentAsBasic_SoAPrivateRepositoryAnswers()
    {
        var (probe, handler) = Create(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        var result = await probe.ProbeAsync("https://gitlab.com/acme/shop", "pat-value-123");

        Assert.AreEqual(GitProbeOutcome.NeedsAuth, result.Outcome);
        Assert.AreEqual("Basic", handler.LastRequest!.Headers.Authorization!.Scheme);
        Assert.AreEqual(Convert.ToBase64String(Encoding.ASCII.GetBytes("token:pat-value-123")),
            handler.LastRequest.Headers.Authorization.Parameter);
    }

    [TestMethod]
    public async Task AWebsiteIsNotARepository()
    {
        var (probe, _) = Create(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>hello</html>", Encoding.UTF8, "text/html"),
        });

        Assert.AreEqual(GitProbeOutcome.NotFound, (await probe.ProbeAsync("https://example.test/acme", null)).Outcome);
    }

    [TestMethod]
    public async Task AMissingAddressIsNotFound()
    {
        var (probe, _) = Create(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        Assert.AreEqual(GitProbeOutcome.NotFound, (await probe.ProbeAsync("https://gitlab.com/acme/missing", null)).Outcome);
    }

    [TestMethod]
    public async Task ATransportFailureIsUnreachable()
    {
        var (probe, _) = Create(_ => throw new HttpRequestException("no route to host"));

        var result = await probe.ProbeAsync("https://git.example.test/acme/shop", null);

        Assert.AreEqual(GitProbeOutcome.Unreachable, result.Outcome);
        Assert.AreEqual("git.example.test", result.Host);
    }

    [TestMethod]
    public async Task ALargeAdvertisementIsNotDownloaded()
    {
        // gitlab-org/gitlab has thousands of refs. The probe must read the prefix and stop, not pull the whole
        // advertisement into memory (which made a reachable host look unreachable once the timeout hit).
        var (probe, _) = Create(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new PrefixOnlyStream()),
        });

        var result = await probe.ProbeAsync("https://gitlab.com/gitlab-org/gitlab", null);

        Assert.AreEqual(GitProbeOutcome.Reachable, result.Outcome);
    }

    [TestMethod]
    [DataRow("git@github.com:acme/shop.git")]
    [DataRow("ssh://git@example.test/acme/shop")]
    [DataRow("not an address")]
    public async Task ItDoesNotProbeWhatItCannotProbe(string url)
    {
        var (probe, handler) = Create(_ => GitAdvertisement());

        var result = await probe.ProbeAsync(url, null);

        Assert.AreEqual(GitProbeOutcome.Unsupported, result.Outcome);
        Assert.AreEqual(0, handler.Calls);
    }

    /// <summary>Returns the advertisement prefix once, then refuses to give another byte.</summary>
    private sealed class PrefixOnlyStream : Stream
    {
        private static readonly byte[] Prefix = Encoding.ASCII.GetBytes("# service=git-upload-pack\n");
        private int _reads;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_reads++ > 0)
                throw new InvalidOperationException("the probe read past the advertisement prefix");

            var count = Math.Min(buffer.Length, Prefix.Length);
            Prefix.AsMemory(0, count).CopyTo(buffer);
            return ValueTask.FromResult(count);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
