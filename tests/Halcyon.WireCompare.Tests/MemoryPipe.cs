using System;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// An in-process pipe: what is written to <see cref="Writer"/> is read from <see cref="Reader"/>, in order, with no limit on what is buffered (a test that floods the driver is not stopped by the operating system's pipe size).
    /// Disposing the writer ends the reader (end of stream), as the end of a real pipe does.
    /// </summary>
    internal sealed class MemoryPipe
    {
        private readonly Channel<byte[]> _chunks = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });

        public MemoryPipe()
        {
            Reader = new ReadEnd(_chunks.Reader);
            Writer = new WriteEnd(_chunks.Writer);
        }

        public Stream Reader { get; }

        public Stream Writer { get; }

        private sealed class WriteEnd : Stream
        {
            private readonly ChannelWriter<byte[]> _writer;

            public WriteEnd(ChannelWriter<byte[]> writer)
            {
                _writer = writer;
            }

            public override bool CanRead => false;

            public override bool CanSeek => false;

            public override bool CanWrite => true;

            public override long Length => throw new NotSupportedException();

            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

            public override void Flush()
            {
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                throw new NotSupportedException();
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
                if (!_writer.TryWrite(buffer.AsSpan(offset, count).ToArray()))
                    throw new IOException("The pipe is closed.");
            }

            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (!_writer.TryWrite(buffer.ToArray()))
                    throw new IOException("The pipe is closed.");
                return ValueTask.CompletedTask;
            }

            protected override void Dispose(bool disposing)
            {
                _writer.TryComplete();
                base.Dispose(disposing);
            }
        }

        private sealed class ReadEnd : Stream
        {
            private readonly ChannelReader<byte[]> _reader;
            private byte[] _current = Array.Empty<byte>();
            private int _offset;

            public ReadEnd(ChannelReader<byte[]> reader)
            {
                _reader = reader;
            }

            public override bool CanRead => true;

            public override bool CanSeek => false;

            public override bool CanWrite => false;

            public override long Length => throw new NotSupportedException();

            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

            public override void Flush()
            {
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                return ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
            }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                while (_offset >= _current.Length)
                {
                    if (!await _reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                        return 0;
                    if (_reader.TryRead(out byte[] next))
                    {
                        _current = next;
                        _offset = 0;
                    }
                }

                int n = Math.Min(buffer.Length, _current.Length - _offset);
                _current.AsMemory(_offset, n).CopyTo(buffer);
                _offset += n;
                return n;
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
}
