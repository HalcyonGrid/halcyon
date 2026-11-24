using System;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.WireCompare.Leap;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>A stream that reads as the console's standard input does: a blocking read on a pool thread that nothing can interrupt, whatever token the caller gives (the stock <c>ReadAsync</c> of a stream that has no asynchronous read).</summary>
    internal sealed class ConsoleLikeStream : Stream
    {
        private readonly Stream _inner;

        public ConsoleLikeStream(Stream inner)
        {
            _inner = inner;
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return _inner.Read(buffer, offset, count);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            // The token is ignored, as the console's stream ignores it.
            byte[] copy = new byte[buffer.Length];
            return new ValueTask<int>(Task.Run(() =>
            {
                int n = _inner.Read(copy, 0, copy.Length);
                copy.AsMemory(0, n).CopyTo(buffer);
                return n;
            }));
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>
    /// The production standard input (F8): every test used a memory pipe, which honours a cancellation token, so nothing showed that the console's own stream does not: the 60-second first-message timeout could not fire against a silent viewer,
    /// and after an unattended refusal the driver stayed alive until the viewer closed the pipe. These use an operating-system pipe that is never closed, and a stream that reads as the console does.
    /// </summary>
    [TestFixture]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public class StandardInputTests
    {
        [Test]
        public async Task The_first_message_timeout_fires_against_a_silent_viewer_on_a_real_pipe_that_never_closes()
        {
            AnonymousPipeServerStream viewerEnd = new AnonymousPipeServerStream(PipeDirection.Out);
            AnonymousPipeClientStream driverEnd = new AnonymousPipeClientStream(PipeDirection.In, viewerEnd.ClientSafePipeHandle);
            StringWriter log = new StringWriter(CultureInfo.InvariantCulture);
            using MemoryStream output = new MemoryStream();
            try
            {
                Task<int> drive = Task.Run(() => LeapCommands.Drive(new[] { "--attended" }, new ConsoleLikeStream(driverEnd), output, log, TimeSpan.FromSeconds(1)));
                Assert.That(await drive.WaitAsync(DriverHarness.Bound), Is.EqualTo(Driver.Fault), "the viewer sent nothing and kept the pipe open: the timeout ends the driver");
                Assert.That(log.ToString(), Does.Contain("first message"));
            }
            finally
            {
                // The viewer's end goes first: the driver's reading thread then sees the end of the pipe and finishes.
                viewerEnd.Dispose();
                driverEnd.Dispose();
            }
        }

        [Test]
        public async Task After_an_unattended_refusal_the_driver_ends_within_a_bound_although_the_viewer_never_closes_the_pipe()
        {
            string directory = Path.Combine(Path.GetTempPath(), "wire-stdin-" + Path.GetRandomFileName());
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            string labels = Path.Combine(directory, "grids");
            File.WriteAllText(labels, "halcyontest = halcyon\nsecondlife = sl\n");
            File.SetUnixFileMode(labels, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            await using FakeViewer viewer = new FakeViewer { Grid = "agni" };
            try
            {
                viewer.Start();
                StringWriter log = new StringWriter(CultureInfo.InvariantCulture);
                Task<int> drive = Task.Run(() => LeapCommands.Drive(new[] { "--unattended", "--grid", "halcyon", "--scenario", "idle-60", "--dir", directory, "--grid-labels", labels }, new ConsoleLikeStream(viewer.DriverInput), viewer.DriverOutput, log));
                Assert.That(await drive.WaitAsync(DriverHarness.Bound), Is.EqualTo(Driver.Refused), log.ToString());
                await viewer.WaitForQuitAsync();
                Assert.That(viewer.QuitRequested, Is.True, "the viewer was asked to quit; it has not closed the pipe, and the driver does not wait for it to");
                Assert.That(viewer.Chats, Is.Empty);
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        [Test]
        public async Task The_background_stream_carries_the_bytes_and_the_end_of_the_source_and_a_cancelled_read_returns_at_once()
        {
            MemoryPipe source = new MemoryPipe();
            BackgroundReadStream stream = new BackgroundReadStream(new ConsoleLikeStream(source.Reader));
            byte[] hello = { 1, 2, 3, 4, 5 };
            source.Writer.Write(hello, 0, hello.Length);
            byte[] got = new byte[10];
            int n = await stream.ReadAsync(got.AsMemory(), CancellationToken.None);
            Assert.That(got[..n], Is.EqualTo(hello));
            using CancellationTokenSource cancel = new CancellationTokenSource(100);
            Assert.That(async () => await stream.ReadAsync(got.AsMemory(), cancel.Token).AsTask().WaitAsync(TimeSpan.FromSeconds(5)), Throws.InstanceOf<OperationCanceledException>());
            source.Writer.Write(hello, 0, 2);
            source.Writer.Dispose();
            Assert.That(await stream.ReadAsync(got.AsMemory(), CancellationToken.None), Is.EqualTo(2));
            Assert.That(await stream.ReadAsync(got.AsMemory(), CancellationToken.None), Is.Zero, "the end of the source is the end of the stream");
        }
    }
}
