using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.Testing
{
    /// <summary>
    /// A request written to a socket by hand, so that a test can send the head of a request that declares a body it never sends (a server that reads the body before it has checked the
    /// caller waits for it, and the test sees no answer), and read the status that comes back. Handoff brief 64 stage a.
    /// </summary>
    public static class RawHttp
    {
        /// <summary>
        /// Sends <paramref name="method"/> <paramref name="path"/> with the given headers (one per string, no line ends) and the body when there is one, then reads the answer for at most
        /// five seconds. A status of -1 is no answer in that time.
        /// </summary>
        public static async Task<(int Status, string Body)> Send(int port, string method, string path, string[] headers, byte[] body)
        {
            using (TcpClient client = new TcpClient())
            {
                await client.ConnectAsync(IPAddress.Loopback, port);
                NetworkStream stream = client.GetStream();

                StringBuilder head = new StringBuilder();
                head.Append(method).Append(' ').Append(path).Append(" HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n");
                foreach (string header in headers)
                    head.Append(header).Append("\r\n");
                head.Append("\r\n");

                byte[] headBytes = Encoding.UTF8.GetBytes(head.ToString());
                await stream.WriteAsync(headBytes, 0, headBytes.Length);
                if (body != null && body.Length > 0)
                    await stream.WriteAsync(body, 0, body.Length);

                using (CancellationTokenSource limit = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                {
                    MemoryStream answer = new MemoryStream();
                    byte[] buffer = new byte[4096];
                    try
                    {
                        while (true)
                        {
                            int n = await stream.ReadAsync(buffer, 0, buffer.Length, limit.Token);
                            if (n == 0)
                                break;
                            answer.Write(buffer, 0, n);
                            string text = Encoding.UTF8.GetString(answer.ToArray());
                            int end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                            if (end >= 0 && Complete(text, end))
                                break;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        if (answer.Length == 0)
                            return (-1, null);
                    }

                    string all = Encoding.UTF8.GetString(answer.ToArray());
                    if (all.Length < 12)
                        return (-1, null);
                    int status = int.Parse(all.Substring(9, 3));
                    int bodyStart = all.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4;
                    return (status, bodyStart > 3 ? all.Substring(bodyStart) : String.Empty);
                }
            }
        }

        private static bool Complete(string text, int headEnd)
        {
            int at = text.IndexOf("Content-Length:", StringComparison.OrdinalIgnoreCase);
            if (at < 0)
                return false;
            int lineEnd = text.IndexOf("\r\n", at, StringComparison.Ordinal);
            int length = int.Parse(text.Substring(at + 15, lineEnd - at - 15).Trim());
            return text.Length - (headEnd + 4) >= length;
        }
    }
}
