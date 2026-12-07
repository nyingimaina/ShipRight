using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Ssh;

namespace ShipRight.Tests.Modules.Ssh;

[TestClass]
public class SshShellProtocolTests
{
    [TestMethod]
    public void Resize_IsClampedToWhatATerminalCanUse()
    {
        Assert.IsTrue(SshShellProtocol.TryParseControl(
            """{"type":"resize","cols":5000,"rows":9000}""", out var huge));
        Assert.AreEqual(500, huge.Columns);
        Assert.AreEqual(200, huge.Rows);

        Assert.IsTrue(SshShellProtocol.TryParseControl(
            """{"type":"resize","cols":1,"rows":1}""", out var tiny));
        Assert.AreEqual(20, tiny.Columns);
        Assert.AreEqual(5, tiny.Rows);
    }

    [TestMethod]
    public void Resize_KeepsSensibleValues()
    {
        Assert.IsTrue(SshShellProtocol.TryParseControl(
            """{"type":"resize","cols":120,"rows":40}""", out var control));
        Assert.AreEqual(120, control.Columns);
        Assert.AreEqual(40, control.Rows);
    }

    [TestMethod]
    public void AnythingElse_IsNotAControlMessage()
    {
        Assert.IsFalse(SshShellProtocol.TryParseControl("not json", out _));
        Assert.IsFalse(SshShellProtocol.TryParseControl("""{"type":"input","data":"ls"}""", out _));
        Assert.IsFalse(SshShellProtocol.TryParseControl("""{"type":"resize","cols":0,"rows":0}""", out _));
    }

    [TestMethod]
    public void Ping_IsRecognised_AndNothingElseIs()
    {
        Assert.IsTrue(SshShellProtocol.IsPing("""{"type":"ping"}"""));
        Assert.IsFalse(SshShellProtocol.IsPing("""{"type":"pong"}"""));
        Assert.IsFalse(SshShellProtocol.IsPing("not json"));
        Assert.IsFalse(SshShellProtocol.TryParseControl("""{"type":"ping"}""", out _));
    }

    [TestMethod]
    public void AStartFolder_IsQuotedForTheShell()
    {
        Assert.AreEqual("'/srv/app'", SshShellProtocol.Quote("/srv/app"));
        Assert.AreEqual("'/srv/it'\\''s here'", SshShellProtocol.Quote("/srv/it's here"));
        Assert.IsNull(SshShellProtocol.ChangeDirectory("  "));
        Assert.AreEqual("cd '/srv/app' 2>/dev/null", SshShellProtocol.ChangeDirectory("/srv/app"));
    }

    [TestMethod]
    public void TheHandshake_MustComeFromThisOrigin()
    {
        Assert.IsTrue(SshShellProtocol.SameOrigin("https://shipright.example.com", "shipright.example.com"));
        Assert.IsTrue(SshShellProtocol.SameOrigin("http://127.0.0.1:5200", "127.0.0.1:5200"));
        Assert.IsTrue(SshShellProtocol.SameOrigin(null, "127.0.0.1:5200"));
        Assert.IsFalse(SshShellProtocol.SameOrigin("https://evil.example", "shipright.example.com"));
        Assert.IsFalse(SshShellProtocol.SameOrigin("null", "shipright.example.com"));
    }
}
