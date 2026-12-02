using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Database;

namespace ShipRight.Tests.Modules.Database;

/// <summary>
/// A failed upload used to surface as "Connection failed to establish within 30000 milliseconds", which reads like a
/// SQL problem. The message must name the transport and the host so the next step is obvious.
/// </summary>
[TestClass]
public class DatabaseUploadFailureTests
{
    [TestMethod]
    public void UploadFailure_NamesTheHostAndTheReason()
    {
        var message = DatabaseOrchestrator.UploadFailure("100.121.70.4",
            new TimeoutException("Connection failed to establish within 30000 milliseconds."));

        StringAssert.Contains(message, "100.121.70.4");
        StringAssert.Contains(message, "could not be uploaded");
        StringAssert.Contains(message, "30000 milliseconds");
    }
}
