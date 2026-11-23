using Halcyon.Testing;
using NUnit.Framework;

/// <summary>
/// Removes the directories <see cref="TestTemp"/> made when the test assembly's last test has run. Compiled into each test project that uses the shared scene helpers (a link in its project file; this
/// folder is not compiled into Halcyon.Testing, which has no NUnit). A process exit hook alone was not enough: the test host is often ended without running it.
/// </summary>
[SetUpFixture]
public class TestTempSetUp
{
    [OneTimeTearDown]
    public void RemoveTestTemp()
    {
        TestTemp.RemoveAll();
    }
}
