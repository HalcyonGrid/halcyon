using System;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Halcyon.WireCompare.Leap
{
    /// <summary>
    /// The driver's standard input as a stream that **can be cancelled**. The console's input stream does a blocking read on a pool thread and ignores a cancellation token, so a timeout or a cancel could not interrupt a read of a viewer that is
    /// silent: the first-message timeout never fired, and the driver stayed alive after it had asked the viewer to quit until the viewer closed the pipe. Here one dedicated background thread (marked <see cref="Thread.IsBackground"/>, so
    /// that the end of the process is never held up by it) does the blocking reads and hands the bytes over through a bounded channel; the reader waits on the channel with its token. The bytes and the end of the stream are the same as the source's.
    /// </summary>
    internal sealed class BackgroundReadStream : Stream
    {
        private readonly Channel<byte[]> _chunks = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(16) { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait });
        private byte[] _current = Array.Empty<byte>();
        private int _offset;

        public BackgroundReadStream(Stream source)
        {
            ArgumentNullException.ThrowIfNull(source);
            Thread thread = new Thread(() => Pump(source)) { IsBackground = true, Name = "halcyon-wire input" };
            thread.Start();
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        private void Pump(Stream source)
        {
            try
            {
                byte[] buffer = new byte[1 << 16];
                while (true)
                {
                    int n = source.Read(buffer, 0, buffer.Length);
                    if (n <= 0)
                        break;
                    _chunks.Writer.WriteAsync(buffer.AsSpan(0, n).ToArray()).AsTask().GetAwaiter().GetResult();
                }

                _chunks.Writer.TryComplete();
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or UnauthorizedAccessException or ChannelClosedException)
            {
                _chunks.Writer.TryComplete(new IOException("The input ended with an error."));
            }
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0)
                return 0;
            while (_offset >= _current.Length)
            {
                try
                {
                    if (!await _chunks.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                        return 0;
                }
                catch (ChannelClosedException e) when (e.InnerException != null)
                {
                    throw new IOException("The input ended with an error.");
                }

                if (_chunks.Reader.TryRead(out byte[] next))
                {
                    _current = next;
                    _offset = 0;
                }
            }

            int count = Math.Min(buffer.Length, _current.Length - _offset);
            _current.AsMemory(_offset, count).CopyTo(buffer);
            _offset += count;
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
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
}
