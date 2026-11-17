using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using NUnitAssert = NUnit.Framework.Assert;

namespace Halcyon.ServiceHost.Tests.Contract
{
    /// <summary>
    /// The region token's contract against a running service (ADR 0033 point 4, ADR 0029 point 5): a call with no <c>Authorization</c>
    /// header, with a wrong token (of the right length, a shorter one and a longer one), with another scheme, with an empty bearer
    /// value and with the header twice (even when both are the right token) is refused with the <b>same</b> status, headers and
    /// body bytes, so the answer says nothing about which part was wrong; the right token is let through. The token travels in
    /// the header, never in the URL.
    /// </summary>
    public static class TokenContract
    {
        /// <param name="url">A route of the service that needs the token.</param>
        /// <param name="token">The service's token.</param>
        /// <param name="method">The method the route takes (GET by default).</param>
        /// <param name="jsonBody">The body to send with it, or null.</param>
        /// <param name="previousToken">The service's previous token during a rotation, or null: it must be let through as the token is, and
        /// a third token (neither of the two) is refused with the identical 401.</param>
        public static async Task Assert(string url, string token, HttpMethod method = null, string jsonBody = null, string previousToken = null)
        {
            method = method ?? HttpMethod.Get;
            Uri uri = new Uri(url);

            List<Refusal> refusals = new List<Refusal>
            {
                await Send(uri, method, jsonBody, null, "no header"),
                await Send(uri, method, jsonBody, "Bearer " + new string('x', token.Length), "a wrong token of the same length"),
                await Send(uri, method, jsonBody, "Bearer " + token.Substring(0, token.Length - 1), "the right token cut by one character"),
                await Send(uri, method, jsonBody, "Bearer " + token + "x", "the right token and one more character"),
                await Send(uri, method, jsonBody, "Bearer x", "a short wrong token"),
                await Send(uri, method, jsonBody, "Bearer", "no value"),
                await Send(uri, method, jsonBody, "Basic " + token, "another scheme"),
                await RawTwice(uri, method, jsonBody, token),
            };

            Refusal first = refusals[0];
            NUnitAssert.That(first.Status, Is.EqualTo(401), first.Name);
            foreach (Refusal other in refusals)
            {
                NUnitAssert.That(other.Status, Is.EqualTo(401), other.Name);
                NUnitAssert.That(other.Body, Is.EqualTo(first.Body), other.Name + " got a different body from " + first.Name);
                NUnitAssert.That(other.Headers, Is.EqualTo(first.Headers), other.Name + " got different headers from " + first.Name);
            }

            Refusal good = await Send(uri, method, jsonBody, "Bearer " + token, "the right token");
            NUnitAssert.That(good.Status, Is.EqualTo(200), "the right token must be let through");

            if (previousToken != null)
            {
                Refusal previous = await Send(uri, method, jsonBody, "Bearer " + previousToken, "the previous token");
                NUnitAssert.That(previous.Status, Is.EqualTo(200), "the previous token is accepted during a rotation");

                // A third token, of each length, and the two joined, are refused exactly as no token is.
                foreach (string third in new[] { new string('y', token.Length), new string('y', previousToken.Length), token + previousToken, previousToken + token })
                {
                    Refusal other = await Send(uri, method, jsonBody, "Bearer " + third, "a third token");
                    NUnitAssert.That(other.Status, Is.EqualTo(401), other.Name);
                    NUnitAssert.That(other.Body, Is.EqualTo(first.Body), "a third token got a different body from no header");
                    NUnitAssert.That(other.Headers, Is.EqualTo(first.Headers), "a third token got different headers from no header");
                }
            }
        }

        private sealed class Refusal
        {
            public string Name;
            public int Status;
            public string Body;
            public string Headers;
        }

        private static async Task<Refusal> Send(Uri uri, HttpMethod method, string jsonBody, string authorization, string name)
        {
            using (HttpClient client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) })
            using (HttpRequestMessage request = new HttpRequestMessage(method, uri))
            {
                if (jsonBody != null)
                    request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                if (authorization != null)
                    request.Headers.TryAddWithoutValidation("Authorization", authorization);

                using (HttpResponseMessage response = await client.SendAsync(request))
                {
                    // Date is the one header that legitimately differs between two answers.
                    IEnumerable<string> headers = response.Headers.Concat(response.Content.Headers)
                        .Where(h => !h.Key.Equals("Date", StringComparison.OrdinalIgnoreCase))
                        .Select(h => h.Key + ": " + String.Join(",", h.Value))
                        .OrderBy(h => h, StringComparer.Ordinal);

                    return new Refusal
                    {
                        Name = name,
                        Status = (int)response.StatusCode,
                        Body = await response.Content.ReadAsStringAsync(),
                        Headers = String.Join("\n", headers),
                    };
                }
            }
        }

        /// <summary>The header twice, both the right token, on the wire as two lines (HttpClient would join them into one).</summary>
        private static async Task<Refusal> RawTwice(Uri uri, HttpMethod method, string jsonBody, string token)
        {
            byte[] content = Encoding.UTF8.GetBytes(jsonBody ?? String.Empty);
            StringBuilder request = new StringBuilder();
            request.Append(method.Method).Append(' ').Append(uri.PathAndQuery).Append(" HTTP/1.1\r\n");
            request.Append("Host: ").Append(uri.Authority).Append("\r\n");
            request.Append("Authorization: Bearer ").Append(token).Append("\r\n");
            request.Append("Authorization: Bearer ").Append(token).Append("\r\n");
            if (jsonBody != null)
                request.Append("Content-Type: application/json\r\nContent-Length: ").Append(content.Length).Append("\r\n");
            request.Append("Connection: close\r\n\r\n");

            using (TcpClient tcp = new TcpClient())
            {
                await tcp.ConnectAsync(uri.Host, uri.Port);
                NetworkStream stream = tcp.GetStream();
                byte[] head = Encoding.ASCII.GetBytes(request.ToString());
                await stream.WriteAsync(head);
                await stream.WriteAsync(content);

                using (System.IO.MemoryStream all = new System.IO.MemoryStream())
                {
                    await stream.CopyToAsync(all);
                    string text = Encoding.UTF8.GetString(all.ToArray());
                    int split = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    string[] lines = text.Substring(0, split).Split("\r\n");
                    int status = int.Parse(lines[0].Split(' ')[1]);

                    IEnumerable<string> headers = lines.Skip(1)
                        .Where(h => !h.StartsWith("Date:", StringComparison.OrdinalIgnoreCase) && !h.StartsWith("Connection:", StringComparison.OrdinalIgnoreCase))
                        .Select(h => { int colon = h.IndexOf(':'); return h.Substring(0, colon) + ": " + h.Substring(colon + 1).Trim(); })
                        .OrderBy(h => h, StringComparer.Ordinal);

                    return new Refusal
                    {
                        Name = "the header twice",
                        Status = status,
                        Body = text.Substring(split + 4),
                        Headers = String.Join("\n", headers),
                    };
                }
            }
        }
    }
}
