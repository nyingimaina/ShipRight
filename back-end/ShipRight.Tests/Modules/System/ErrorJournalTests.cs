using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.System;

namespace ShipRight.Tests.Modules.Observability;

// Someone without SSH must still be able to find out what failed. The journal keeps the request id they already see.
[TestClass]
public class ErrorJournalTests
{
    [TestMethod]
    public void RecordsTheTypePathAndARedactedMessage()
    {
        var journal = new ErrorJournal();

        journal.Record("r1", "/api/bootstrap/apply", new InvalidOperationException("login failed token=ghp_abcdefghijklmnopqrstuvwxyz0123456789"));

        var entry = journal.Find("r1");
        Assert.IsNotNull(entry);
        Assert.AreEqual("InvalidOperationException", entry.Type);
        Assert.AreEqual("/api/bootstrap/apply", entry.Path);
        Assert.IsFalse(entry.Message.Contains("ghp_"));
        StringAssert.Contains(entry.Message, "login failed");
    }

    [TestMethod]
    public void AnUnknownRequestId_IsNull()
    {
        Assert.IsNull(new ErrorJournal().Find("nope"));
    }

    [TestMethod]
    public void OnlyTheNewestFiftyAreKept()
    {
        var journal = new ErrorJournal();
        for (var i = 0; i < 60; i++)
            journal.Record($"r{i}", "/api/x", new InvalidOperationException("boom"));

        Assert.IsNull(journal.Find("r0"));
        Assert.IsNotNull(journal.Find("r59"));
    }
}
