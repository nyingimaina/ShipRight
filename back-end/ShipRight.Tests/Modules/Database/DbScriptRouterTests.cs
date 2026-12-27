using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Database;
using ShipRight.Shared.Tenancy;

namespace ShipRight.Tests.Modules.Database;

[TestClass]
public class DbScriptRouterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sr-dbrouter-" + Guid.NewGuid().ToString("N"));
    private readonly DbScriptStore _store;
    private static readonly IServiceProvider Services =
        new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();

    public DbScriptRouterTests() => _store = new DbScriptStore(_root);

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { /* best-effort */ }
    }

    private sealed class MaxBody : IHttpMaxRequestBodySizeFeature
    {
        public bool IsReadOnly { get; set; }
        public long? MaxRequestBodySize { get; set; }
    }

    private sealed class Company(Guid? id) : ICompanyContext
    {
        public Guid? CompanyId { get; } = id;
        public bool IsSystem => false;
        public Guid RequireCompanyId() => CompanyId ?? throw new InvalidOperationException("no company");
        public IDisposable BeginSystemScope() => new Noop();
        private sealed class Noop : IDisposable { public void Dispose() { } }
    }

    private static DefaultHttpContext UploadContext(string body, MaxBody? maxBody = null)
    {
        var http = new DefaultHttpContext { RequestServices = Services };
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        http.Response.Body = new MemoryStream();
        if (maxBody is not null) http.Features.Set<IHttpMaxRequestBodySizeFeature>(maxBody);
        return http;
    }

    private static DefaultHttpContext FreshContext()
    {
        var http = new DefaultHttpContext { RequestServices = Services };
        http.Response.Body = new MemoryStream();
        return http;
    }

    private static async Task<(int Status, string Body)> Execute(IResult result, HttpContext http)
    {
        await result.ExecuteAsync(http);
        http.Response.Body.Position = 0;
        using var reader = new StreamReader(http.Response.Body);
        return (http.Response.StatusCode, await reader.ReadToEndAsync());
    }

    private static string TokenFrom(string json) =>
        JsonDocument.Parse(json).RootElement.GetProperty("token").GetString()!;

    [TestMethod]
    public void Upload_lets_a_script_up_to_the_store_limit_through_kestrel()
    {
        var feature = new MaxBody { MaxRequestBodySize = 30_000_000 };
        DbScriptRouter.RaiseUploadLimit(UploadContext("", feature).Request);

        Assert.IsTrue(feature.MaxRequestBodySize >= DbScriptStore.MaxBytes,
            "the route's own 1 GB store limit must be reachable through Kestrel");
    }

    [TestMethod]
    public async Task Upload_then_preview_gives_back_the_same_sql()
    {
        var company = new Company(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"));
        var http = UploadContext("SELECT 42;");
        var upload = await DbScriptRouter.UploadAsync("migrate.sql", http.Request, _store, company, default);
        var (status, body) = await Execute(upload, http);

        Assert.AreEqual(200, status);
        var token = TokenFrom(body);
        Assert.AreEqual("migrate.sql", JsonDocument.Parse(body).RootElement.GetProperty("fileName").GetString());

        var preview = await DbScriptRouter.PreviewAsync(token, _store, company, default);
        var previewHttp = new DefaultHttpContext { RequestServices = Services };
        previewHttp.Response.Body = new MemoryStream();
        var (previewStatus, previewBody) = await Execute(preview, previewHttp);
        Assert.AreEqual(200, previewStatus);
        Assert.AreEqual("SELECT 42;", previewBody);
    }

    [TestMethod]
    public async Task Upload_refuses_a_non_sql_file_with_a_plain_message()
    {
        var http = UploadContext("echo hi");
        var result = await DbScriptRouter.UploadAsync("run.sh", http.Request, _store, new Company(Guid.NewGuid()), default);
        var (status, body) = await Execute(result, http);

        Assert.AreEqual(400, status);
        Assert.IsTrue(JsonDocument.Parse(body).RootElement.GetProperty("isError").GetBoolean());
    }

    [TestMethod]
    public async Task Preview_of_an_unknown_token_says_so()
    {
        var result = await DbScriptRouter.PreviewAsync("0123456789abcdef0123456789abcdef", _store, new Company(Guid.NewGuid()), default);
        var (status, body) = await Execute(result, FreshContext());

        Assert.AreEqual(404, status);
        StringAssert.Contains(body, "expired or was already run");
    }

    [TestMethod]
    public async Task Preview_of_a_large_script_has_the_too_large_shape_the_runner_expects()
    {
        var store = new DbScriptStore(_root, maxPreviewBytes: 16);
        var company = new Company(Guid.NewGuid());
        var http = UploadContext("SELECT 123456789;");
        var upload = await DbScriptRouter.UploadAsync("big.sql", http.Request, store, company, default);
        await upload.ExecuteAsync(http);
        var token = TokenFrom(ToText(http));

        var preview = await DbScriptRouter.PreviewAsync(token, store, company, default);
        var (status, body) = await Execute(preview, FreshContext());

        Assert.AreEqual(400, status);
        using var json = JsonDocument.Parse(body);
        Assert.IsTrue(json.RootElement.GetProperty("tooLarge").GetBoolean());
        Assert.AreEqual(17, json.RootElement.GetProperty("sizeBytes").GetInt64());
        Assert.IsTrue(json.RootElement.GetProperty("isError").GetBoolean());
    }

    private static string ToText(HttpContext http)
    {
        http.Response.Body.Position = 0;
        return new StreamReader(http.Response.Body).ReadToEnd();
    }
}
