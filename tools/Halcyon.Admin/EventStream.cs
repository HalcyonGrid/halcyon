using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.Admin
{
    /// <summary>One server-sent event: its id, its name (<c>message</c> when it has none) and its data lines joined with line breaks.</summary>
    internal sealed record SseEvent(string Id, string Name, string Data);

    /// <summary>
    /// Reads server-sent events from a stream the server controls, so every size is bounded: a line is at most <see cref="MaxLineLength"/> characters and an event's data
    /// <see cref="MaxDataLength"/>; a server that sends more is a bad answer, not an out-of-memory. Comments (heartbeats) are dropped. Nothing is printed here.
    /// </summary>
    internal sealed class SseReader
    {
        public const int MaxLineLength = 64 * 1024;
        public const int MaxDataLength = 256 * 1024;

        private readonly StreamReader m_reader;
        private readonly char[] m_buffer = new char[4096];
        private int m_start;
        private int m_end;
        private bool m_skipLineFeed;

        public SseReader(Stream stream)
        {
            m_reader = new StreamReader(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, bufferSize: 4096);
        }

        /// <summary>The next event, or null when the stream has ended. Throws <see cref="OperationCanceledException"/> when <paramref name="cancel"/> is cancelled.</summary>
        public async Task<SseEvent> ReadAsync(CancellationToken cancel)
        {
            string id = null, name = null;
            StringBuilder data = null;
            while (true)
            {
                string line = await ReadLineAsync(cancel);
                if (line == null)
                    return null;

                if (line.Length == 0)
                {
                    if (data != null || name != null)
                        return new SseEvent(id, name ?? "message", data?.ToString() ?? string.Empty);
                    id = null;
                    continue;
                }

                if (line[0] == ':')
                    continue; // a comment: the heartbeat

                int colon = line.IndexOf(':');
                string field = colon < 0 ? line : line.Substring(0, colon);
                string value = colon < 0 ? string.Empty : line.Substring(colon + 1);
                if (value.StartsWith(' '))
                    value = value.Substring(1);

                switch (field)
                {
                    case "id":
                        id = value;
                        break;
                    case "event":
                        name = value;
                        break;
                    case "data":
                        data ??= new StringBuilder();
                        if (data.Length + value.Length + 1 > MaxDataLength)
                            throw new ApiFailure(0, "bad_answer", "An event of the stream is larger than " + MaxDataLength / 1024 + " KiB.");
                        if (data.Length > 0)
                            data.Append('\n');
                        data.Append(value);
                        break;
                }
            }
        }

        private async Task<string> ReadLineAsync(CancellationToken cancel)
        {
            StringBuilder line = new StringBuilder();
            while (true)
            {
                if (m_start >= m_end)
                {
                    m_end = await m_reader.ReadAsync(m_buffer.AsMemory(), cancel);
                    m_start = 0;
                    if (m_end == 0)
                        return line.Length == 0 ? null : line.ToString();
                }

                while (m_start < m_end)
                {
                    char c = m_buffer[m_start++];
                    if (m_skipLineFeed)
                    {
                        m_skipLineFeed = false;
                        if (c == '\n')
                            continue;
                    }

                    if (c == '\n')
                        return line.ToString();
                    if (c == '\r')
                    {
                        m_skipLineFeed = true;
                        return line.ToString();
                    }

                    if (line.Length >= MaxLineLength)
                        throw new ApiFailure(0, "bad_answer", "A line of the stream is longer than " + MaxLineLength / 1024 + " KiB.");
                    line.Append(c);
                }
            }
        }
    }
}
