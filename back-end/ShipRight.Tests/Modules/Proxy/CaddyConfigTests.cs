using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Proxy;

namespace ShipRight.Tests.Modules.Proxy;

[TestClass]
public class CaddyConfigTests
{
    [TestMethod]
    public void RendersOneSitePerHostname_PointingAtItsLoopbackPort()
    {
        var text = CaddyConfig.Render([
            new CaddySite("shop.example.com", 21_001),
            new CaddySite("Blog.Example.com", 21_002),
        ]);

        StringAssert.Contains(text, "shop.example.com {");
        StringAssert.Contains(text, "blog.example.com {");
        StringAssert.Contains(text, "reverse_proxy 127.0.0.1:21001");
        StringAssert.Contains(text, "reverse_proxy 127.0.0.1:21002");
        StringAssert.Contains(text, "encode zstd gzip");
    }

    [TestMethod]
    public void NeverWritesAnInvalidHostnameOrPort()
    {
        var text = CaddyConfig.Render([
            new CaddySite("https://shop.example.com/path", 21_001),
            new CaddySite("shop.example.com", 0),
            new CaddySite("good.example.com", 21_003),
        ]);

        StringAssert.Contains(text, "good.example.com {");
        Assert.IsFalse(text.Contains("shop.example.com"));
        Assert.IsFalse(text.Contains("https://"));
    }

    [TestMethod]
    public void DuplicateNamesKeepOneSite()
    {
        var text = CaddyConfig.Render([
            new CaddySite("shop.example.com", 21_001),
            new CaddySite("SHOP.example.com", 21_002),
        ]);

        Assert.AreEqual(1, text.Split("shop.example.com", StringSplitOptions.None).Length - 1);
        StringAssert.Contains(text, "21002");
    }

    [TestMethod]
    public void EmptyMeansNoPublicSites_NotAnEmptyFile()
    {
        StringAssert.Contains(CaddyConfig.Render([]), "No public sites yet");
    }

    [TestMethod]
    public void LoopbackPortsAreStableAndInsideTheAllocatedRange()
    {
        var first = ProxyPorts.For("shop");
        var again = ProxyPorts.For("shop");
        var other = ProxyPorts.For("blog");

        Assert.AreEqual(first, again);
        Assert.AreNotEqual(first, other);
        Assert.IsTrue(first is >= ProxyPorts.First and < ProxyPorts.First + ProxyPorts.Count);
        Assert.IsTrue(other is >= ProxyPorts.First and < ProxyPorts.First + ProxyPorts.Count);
    }
}
