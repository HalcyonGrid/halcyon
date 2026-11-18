using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.AdminApi;
using Halcyon.AdminApi.Tokens;

namespace Halcyon.Admin.Tests
{
    internal sealed class CliResult
    {
        public int Exit { get; init; }

        public string Out { get; init; }

        public string Error { get; init; }

        public JsonDocument Json() => JsonDocument.Parse(Out);
    }

    /// <summary>Runs the tool in process with a fixed environment, a terminal that is or is not there, and a handler of the test's choosing.</summary>
    internal static class Cli
    {
        public static async Task<CliResult> Run(IDictionary<string, string> variables, string[] args, string input = null, Func<string, string> secrets = null, HttpMessageHandler handler = null, bool terminal = false, bool outputIsTerminal = false,
            TextReader reader = null, System.Threading.CancellationToken cancel = default, Func<string, System.Threading.CancellationToken, string> cancellableSecrets = null)
        {
            StringWriter output = new StringWriter();
            StringWriter error = new StringWriter();
            CliEnvironment env = new CliEnvironment
            {
                Out = output,
                Error = error,
                In = reader ?? new StringReader(input ?? string.Empty),
                InputIsTerminal = terminal,
                OutputIsTerminal = outputIsTerminal,
                GetVariable = name => variables != null && variables.TryGetValue(name, out string value) ? value : null,
                ReadSecret = cancellableSecrets ?? ((prompt, _) => secrets?.Invoke(prompt)),
                Handler = handler,
                Delay = (_, _) => Task.CompletedTask,
            };
            int exit = await AdminCli.RunAsync(args, env, cancel);
            return new CliResult { Exit = exit, Out = output.ToString(), Error = error.ToString() };
        }

        public static Task<CliResult> Run(params string[] args) => Run(null, args);
    }

    /// <summary>A handler that records what was sent and answers from a function: for what needs no server.</summary>
    internal sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, (int Status, string Body, Action<HttpResponseMessage> Shape)> m_answer;

        public RecordingHandler(Func<HttpRequestMessage, (int, string, Action<HttpResponseMessage>)> answer)
        {
            m_answer = answer;
        }

        public RecordingHandler(int status, string body)
            : this(_ => (status, body, null))
        {
        }

        public List<(string Method, string Uri, string Authorization, string Body)> Sent { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, System.Threading.CancellationToken cancel)
        {
            string body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancel);
            Sent.Add((request.Method.Method, request.RequestUri.AbsoluteUri, request.Headers.Authorization?.ToString(), body));
            (int status, string text, Action<HttpResponseMessage> shape) = m_answer(request);
            HttpResponseMessage response = new HttpResponseMessage((System.Net.HttpStatusCode)status) { Content = new StringContent(text, System.Text.Encoding.UTF8, "application/json") };
            shape?.Invoke(response);
            return response;
        }
    }

    /// <summary>A real admin API in process (auth and tokens, accounts in memory, the memory token store) on a free port.</summary>
    internal sealed class ServerFixture : IDisposable
    {
        public ServerFixture(ITokenStore store = null)
        {
            Accounts = new MemoryAccounts();
            AdminApiSettings settings = new AdminApiSettings { Enabled = true, Listen = "127.0.0.1:0" };
            Server = new AdminApiServer(settings, RealApi.LoginAndTokens(Accounts, settings), tokenStore: store);
            Server.Start();
            Url = Server.Addresses.First();
        }

        public MemoryAccounts Accounts { get; }

        public AdminApiServer Server { get; }

        public string Url { get; }

        /// <summary>The variables of a shell that has the address and the admin's password set.</summary>
        public Dictionary<string, string> Shell(string token = null)
        {
            Dictionary<string, string> variables = new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = Url, ["ADMIN_PW"] = MemoryAccounts.AdminPassword };
            if (token != null)
                variables["HALCYON_ADMIN_TOKEN"] = token;
            return variables;
        }

        /// <summary>Logs in through the tool and returns the token it printed.</summary>
        public async Task<string> Login()
        {
            CliResult result = await Cli.Run(Shell(), new[] { "login", "--name", MemoryAccounts.AdminName, "--password-env", "ADMIN_PW" });
            if (result.Exit != 0)
                throw new InvalidOperationException("login failed: " + result.Error);
            return result.Out.Trim();
        }

        public void Dispose()
        {
            Server.Dispose();
        }
    }
}
