using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests.Contract
{
    /// <summary>One answer written on the wire: the status, the headers (the date and the connection header left out, lower-cased names, sorted) and the body.</summary>
    public sealed class RawAnswer
    {
        public int Status;
        public string Headers;
        public string Body;

        /// <summary>The whole answer as text, for a test that asserts what is <b>not</b> in it.</summary>
        public string Text { get { return Status + "\n" + Headers + "\n" + Body; } }
    }

    /// <summary>
    /// A request written by hand with the target exactly as given, on a connection of its own: an HTTP client normalises the target and would never send <c>%3F</c> or
    /// <c>//</c> as it is. Shared by <see cref="PathContract"/> and <see cref="ExemptContract"/>.
    /// </summary>
    public static class RawHttp
    {
        public static async Task<RawAnswer> Send(Uri uri, string method, string target, params string[] headerLines)
        {
            return await Send(uri, method, target, null, headerLines);
        }

        /// <param name="body">The body of a <c>POST</c>, sent with its <c>Content-Length</c>; null sends none (and <c>Content-Length: 0</c> for a <c>POST</c>, <c>PUT</c> or <c>PATCH</c>).</param>
        public static async Task<RawAnswer> Send(Uri uri, string method, string target, string body, params string[] headerLines)
        {
            StringBuilder request = new StringBuilder();
            request.Append(method).Append(' ').Append(target).Append(" HTTP/1.1\r\n");
            request.Append("Host: ").Append(uri.Authority).Append("\r\n");
            foreach (string line in headerLines)
                request.Append(line).Append("\r\n");
            if (body != null || method == "POST" || method == "PUT" || method == "PATCH")
                request.Append("Content-Length: ").Append(Encoding.UTF8.GetByteCount(body ?? String.Empty)).Append("\r\n");
            request.Append("Connection: close\r\n\r\n");
            request.Append(body);

            using (TcpClient tcp = new TcpClient())
            {
                await tcp.ConnectAsync(uri.Host, uri.Port);
                NetworkStream stream = tcp.GetStream();
                await stream.WriteAsync(Encoding.UTF8.GetBytes(request.ToString()));

                using (MemoryStream all = new MemoryStream())
                {
                    using (System.Threading.CancellationTokenSource timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15)))
                        await stream.CopyToAsync(all, timeout.Token);

                    return Parse(method, target, Encoding.UTF8.GetString(all.ToArray()));
                }
            }
        }

        public static RawAnswer Parse(string method, string target, string text)
        {
            int split = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            Assert.That(split, Is.GreaterThan(0), method + " " + target + " got no answer: " + text);

            string[] lines = text.Substring(0, split).Split("\r\n");
            int status = int.Parse(lines[0].Split(' ')[1]);

            // Date differs between answers; Connection is ours.
            IEnumerable<string> headers = lines.Skip(1)
                .Where(h => !h.StartsWith("Date:", StringComparison.OrdinalIgnoreCase) && !h.StartsWith("Connection:", StringComparison.OrdinalIgnoreCase))
                .Select(h => { int colon = h.IndexOf(':'); return h.Substring(0, colon).ToLowerInvariant() + ": " + h.Substring(colon + 1).Trim(); })
                .OrderBy(h => h, StringComparer.Ordinal);

            return new RawAnswer { Status = status, Headers = String.Join("\n", headers), Body = text.Substring(split + 4) };
        }
    }
}
