using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>The test double itself: a viewer that is gone answers no one, and that is not a failure of the test that used it.</summary>
    [TestFixture]
    public class FakeViewerTests
    {
        [Test]
        public async Task A_request_that_arrives_after_the_viewer_has_exited_ends_the_loop_and_does_not_fail_the_disposal()
        {
            // The pipe to the child is closed (the viewer has exited, or the test is shutting it down) while the driver's last request is still being read:
            // the reply cannot be written, and that must end the viewer's loop quietly, as it did in the runs that failed with "The pipe is closed".
            FakeViewer viewer = new FakeViewer();
            viewer.Start(sendFirst: false);
            viewer.Exit();

            byte[] body = Encoding.ASCII.GetBytes("{'pump':'FSTest','data':{'op':'status','reply':'reply-pump','reqid':i1}}");
            byte[] frame = Encoding.ASCII.GetBytes(body.Length + ":");
            viewer.DriverOutput.Write(frame, 0, frame.Length);
            viewer.DriverOutput.Write(body, 0, body.Length);

            await viewer.WaitForAsync("FSTest", "status");

            Assert.That(async () => await viewer.DisposeAsync(), Throws.Nothing);
        }
    }
}
