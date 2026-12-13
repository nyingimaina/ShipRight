using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.JitDeploy;

namespace ShipRight.Tests.Modules.JitDeploy;

[TestClass]
public class JitDeployLockTests
{
    [TestMethod]
    public void Cancel_AsksTheRunningLeaseToStop_AndTheTaskStillReleasesIt()
    {
        var locks = new JitDeployLock();
        using var lease = locks.TryAcquire("k");
        Assert.IsNotNull(lease);

        Assert.IsTrue(locks.Cancel("k"));
        Assert.IsTrue(lease!.Token.IsCancellationRequested);
        Assert.IsTrue(locks.IsHeld("k"), "a cancel asks the task to stop; it does not free the lease out from under it");
        Assert.IsNull(locks.TryAcquire("k"));

        lease.Dispose();
        Assert.IsFalse(locks.IsHeld("k"));
    }

    [TestMethod]
    public void ForceRelease_DropsAStuckLease_AndTheOldLeaseCannotReleaseTheNewOne()
    {
        var locks = new JitDeployLock();
        var stuck = locks.TryAcquire("k")!;

        Assert.IsTrue(locks.ForceRelease("k"));
        Assert.IsTrue(stuck.Token.IsCancellationRequested, "the abandoned task is told to stop too");

        using var fresh = locks.TryAcquire("k");
        Assert.IsNotNull(fresh, "recovery can start after a force release");

        stuck.Dispose();
        Assert.IsTrue(locks.IsHeld("k"), "the abandoned lease must not free the new one when it finally exits");
    }

    [TestMethod]
    public void CancelOrForceRelease_WithNothingRunning_IsFalse()
    {
        var locks = new JitDeployLock();
        Assert.IsFalse(locks.Cancel("k"));
        Assert.IsFalse(locks.ForceRelease("k"));
    }
}
