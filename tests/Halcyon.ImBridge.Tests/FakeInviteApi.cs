using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.ImBridge.Tests
{
    /// <summary>The XMPP server's invite API, in memory: records every call (method, address, credential header, body) and answers as a test says.</summary>
    internal sealed class FakeInviteApi : HttpMessageHandler
    {
        public ConcurrentQueue<(HttpMethod Method, string Url, string Authorization, string Body)> Calls { get; } = new ConcurrentQueue<(HttpMethod, string, string, string)>();
        public Func<string, (HttpStatusCode Status, string Body)> Answer { get; set; }
        public Exception Throw { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content == null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Calls.Enqueue((request.Method, request.RequestUri.ToString(), request.Headers.Authorization?.ToString(), body));
            if (Throw != null)
                throw Throw;

            string username = JsonDocument.Parse(body).RootElement.GetProperty("username").GetString();
            (HttpStatusCode status, string answer) = Answer(username);
            return new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        }
    }
}
