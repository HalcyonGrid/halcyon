using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Halcyon.GridPages.Tests
{
    /// <summary>One request the fake account service received.</summary>
    internal sealed record AccountServiceCall(string Path, string Authorization, string ContentType, string Body);

    /// <summary>
    /// The user server's account service routes, in process on a free port: answers <c>signup/options</c> with the modes it is given (or any status, or nothing at all), and writes down every call it gets. The
    /// real routes and their checks are the user server's own tests; this is what the grid pages' client and pages are tested against.
    /// </summary>
    internal sealed class FakeAccountService : IAsyncDisposable
    {
        public const string Token = "fake-account-service-token-0123456789-abcdef";

        private readonly WebApplication m_app;
        private readonly List<AccountServiceCall> m_calls = new List<AccountServiceCall>();

        public FakeAccountService()
        {
            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            m_app = builder.Build();
            m_app.Map("/{**path}", async (HttpContext context) =>
            {
                string body;
                using (System.IO.StreamReader reader = new System.IO.StreamReader(context.Request.Body))
                    body = await reader.ReadToEndAsync();
                lock (m_calls)
                    m_calls.Add(new AccountServiceCall(context.Request.Path.Value, context.Request.Headers.Authorization.ToString(), context.Request.ContentType, body));

                if (Hang)
                {
                    await Task.Delay(Timeout.Infinite, context.RequestAborted);
                    return;
                }

                string path = context.Request.Path.Value ?? String.Empty;
                bool create = path.EndsWith("/signup/create", StringComparison.Ordinal);
                bool apply = path.EndsWith("/signup/apply", StringComparison.Ordinal);
                bool status = path.EndsWith("/signup/status", StringComparison.Ordinal);
                context.Response.StatusCode = create ? CreateStatus : apply ? ApplyStatus : status ? StatusStatus : Status;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(create ? CreateReply : apply ? ApplyReply : status ? StatusReply : Reply);
            });
            m_app.StartAsync().GetAwaiter().GetResult();
            BaseUrl = m_app.Urls.First().TrimEnd('/');
        }

        public string BaseUrl { get; }

        /// <summary>The status of the answer.</summary>
        public int Status { get; set; } = 200;

        /// <summary>The body of the answer: by default one open mode, <c>invite</c>.</summary>
        public string Reply { get; set; } = "{\"outcome\":\"ok\",\"modes\":[\"invite\"]}";

        /// <summary>The status of the answer to <c>signup/create</c>.</summary>
        public int CreateStatus { get; set; } = 200;

        /// <summary>The body of the answer to <c>signup/create</c>: by default a refusal of the first name, which every page that posts only the form token gets.</summary>
        public string CreateReply { get; set; } = "{\"outcome\":\"bad_first_name\"}";

        /// <summary>The status of the answer to <c>signup/apply</c>.</summary>
        public int ApplyStatus { get; set; } = 200;

        /// <summary>The body of the answer to <c>signup/apply</c>: by default an application received.</summary>
        public string ApplyReply { get; set; } = "{\"outcome\":\"applied\",\"code\":\"ABCDE-FGHJK-MNPQR-STVWX\",\"days\":14}";

        /// <summary>The status of the answer to <c>signup/status</c>.</summary>
        public int StatusStatus { get; set; } = 200;

        /// <summary>The body of the answer to <c>signup/status</c>: by default an application still waiting.</summary>
        public string StatusReply { get; set; } = "{\"outcome\":\"waiting\"}";

        /// <summary>The calls to <c>signup/apply</c> only.</summary>
        public IReadOnlyList<AccountServiceCall> ApplyCalls
        {
            get { return Calls.Where(c => c.Path.EndsWith("/signup/apply", StringComparison.Ordinal)).ToArray(); }
        }

        /// <summary>The calls to <c>signup/status</c> only.</summary>
        public IReadOnlyList<AccountServiceCall> StatusCalls
        {
            get { return Calls.Where(c => c.Path.EndsWith("/signup/status", StringComparison.Ordinal)).ToArray(); }
        }

        /// <summary>The calls to <c>signup/create</c> only.</summary>
        public IReadOnlyList<AccountServiceCall> CreateCalls
        {
            get { return Calls.Where(c => c.Path.EndsWith("/signup/create", StringComparison.Ordinal)).ToArray(); }
        }

        /// <summary>Accept the request and never answer.</summary>
        public bool Hang { get; set; }

        public IReadOnlyList<AccountServiceCall> Calls
        {
            get { lock (m_calls) return m_calls.ToArray(); }
        }

        public async ValueTask DisposeAsync()
        {
            using (CancellationTokenSource limit = new CancellationTokenSource(TimeSpan.FromSeconds(1)))
            {
                try
                {
                    await m_app.StopAsync(limit.Token);
                }
                catch (OperationCanceledException)
                {
                }
            }

            await m_app.DisposeAsync();
        }
    }
}
