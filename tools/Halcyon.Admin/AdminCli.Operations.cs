using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.Admin
{
    /// <summary>
    /// What the typed operations of brief 43 add to the tool (ADR 0037 decisions 9, 13 and 15): <c>--wait</c> follows a job to its end, <c>--all</c> calls each region process in turn
    /// (the client's work: there is no fan-out route), and <c>events tail</c> prints the job event stream as it comes. All three go through the same <see cref="ApiClient"/> and print
    /// only what <see cref="Text.Clean"/> has made safe.
    /// </summary>
    internal static partial class AdminCli
    {
        private const int DefaultMaxEvents = 1000;
        private const int MaxMaxEvents = 100000;

        // ---- --all ----

        private static async Task<int> RunAll(ParsedCommandLine line, CliEnvironment env, CancellationToken cancel, RunState state)
        {
            if (line.Has("url"))
                throw new UsageException("--all takes its addresses from --urls (or " + Credentials.UrlsVariable + "), not --url.");
            string list = line.Value("urls") ?? env.GetVariable(Credentials.UrlsVariable);
            string[] urls = (list ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToArray();
            if (urls.Length == 0)
                throw new UsageException("--all needs the addresses: give --urls URL,URL,... or set " + Credentials.UrlsVariable + ".");
            string key = line.Value("idempotency-key");
            if (key != null && key.Length > 56)
                throw new UsageException("With --all the key gets a suffix for each address (the shared store would answer the second with the first's record): at most 56 characters.");
            bool ownNames = line.Value("confirm") == "all";

            // Every address is checked before anything is sent, so a typo in the last one does not leave the first done.
            List<ParsedCommandLine> lines = new List<ParsedCommandLine>();
            for (int i = 0; i < urls.Length; i++)
            {
                Dictionary<string, List<string>> options = line.Options.ToDictionary(o => o.Key, o => o.Value.ToList(), StringComparer.Ordinal);
                options.Remove("all");
                options.Remove("urls");
                options["url"] = new List<string> { urls[i] };
                if (key != null)
                    options["idempotency-key"] = new List<string> { key + "." + (i + 1).ToString(CultureInfo.InvariantCulture) };
                ParsedCommandLine each = new ParsedCommandLine { Command = line.Command, Options = options, Positionals = line.Positionals };
                new Credentials(env, each, cancel).BaseUri();
                lines.Add(each);
            }

            bool json = OutputIsJson(line);
            if (line.Command.Destructive)
            {
                // One question for every address, asked after the addresses are shown: "every region" is a lot to stop on a slip.
                env.Error.WriteLine("halcyon-admin: about to run \"" + line.Command.Name + "\" on " + urls.Length + " address" + (urls.Length == 1 ? string.Empty : "es") + ":");
                foreach (string url in urls)
                    env.Error.WriteLine("  " + Text.Clean(url, 200));
                if (!line.Has("yes"))
                {
                    if (!env.InputIsTerminal)
                        throw new UsageException(line.Command.Name + " --all needs --yes when there is no terminal to ask at.");
                    env.Error.Write("Type yes to go on: ");
                    string answer = await env.In.ReadLineAsync(cancel).AsTask().WaitAsync(cancel);
                    if (!string.Equals(answer?.Trim(), "yes", StringComparison.OrdinalIgnoreCase))
                    {
                        env.Error.WriteLine("halcyon-admin: not confirmed; nothing was sent.");
                        return ExitCodes.Usage;
                    }
                }
                for (int i = 0; i < lines.Count; i++)
                    lines[i] = WithOption(lines[i], "yes", null);
            }

            int worst = ExitCodes.Ok;
            for (int i = 0; i < lines.Count; i++)
            {
                (json ? env.Error : env.Out).WriteLine("== " + Text.Clean(urls[i], 200));
                int code;
                try
                {
                    ParsedCommandLine each = lines[i];
                    if (ownNames)
                        each = WithOption(each, "confirm", await NameOfProcess(env, each, cancel));
                    code = await RunOne(each, env, cancel, state);
                }
                catch (ApiFailure e)
                {
                    code = ReportFailure(env, e, json);
                }

                if (code == ExitCodes.NotAuthorised || (code != ExitCodes.Ok && worst != ExitCodes.NotAuthorised))
                    worst = code;
            }

            if (worst != ExitCodes.Ok)
                env.Error.WriteLine("halcyon-admin: not every address succeeded; see the lines above.");
            return worst;
        }

        private static ParsedCommandLine WithOption(ParsedCommandLine line, string name, string value)
        {
            Dictionary<string, List<string>> options = line.Options.ToDictionary(o => o.Key, o => o.Value.ToList(), StringComparer.Ordinal);
            options[name] = new List<string> { value };
            return new ParsedCommandLine { Command = line.Command, Options = options, Positionals = line.Positionals };
        }

        /// <summary>A process's own name (<c>GET /v1/process</c>), for <c>--confirm all</c>: the operator named the addresses, and each process's name is what it confirms.</summary>
        private static async Task<string> NameOfProcess(CliEnvironment env, ParsedCommandLine line, CancellationToken cancel)
        {
            CommandSpec info = CommandTable.Find("process", "info");
            Credentials credentials = new Credentials(env, line, cancel);
            Uri baseUri = credentials.BaseUri();
            using ApiClient client = new ApiClient(baseUri, credentials.Token(), env, TimeSpan.FromSeconds(30));
            ApiResponse response = await client.SendAsync(new PlannedRequest { Command = info, PathAndQuery = info.Route }, cancel);
            string name = StringOf(Member(ParseObject(response), "name"));
            if (string.IsNullOrEmpty(name))
                throw new ApiFailure(response.Status, "bad_answer", "The server's answer holds no process name.");
            return name;
        }

        private static JsonNode ParseObject(ApiResponse response)
        {
            try
            {
                return JsonNode.Parse(response.Body, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject
                    ?? throw new ApiFailure(response.Status, "bad_answer", "The server's answer is not a JSON object.");
            }
            catch (Exception e) when (e is JsonException || e is ArgumentException || e is InvalidOperationException)
            {
                throw new ApiFailure(response.Status, "bad_answer", "The server's answer is not JSON of the shape the API sends.");
            }
        }

        // ---- --wait ----

        /// <summary>
        /// Follows the job a <c>202</c> named: polls <c>GET /v1/jobs/{id}</c> each second, says on standard error when its progress changes, prints the finished job and exits 0 only if
        /// it succeeded. A process that stops answering while its own stop job runs is the job doing what it said, and is said so.
        /// </summary>
        private static async Task<int> Follow(CliEnvironment env, ApiResponse accepted, Uri baseUri, string token, bool json, TimeSpan timeout, CancellationToken cancel)
        {
            JsonNode answer = ParseObject(accepted);
            string id = StringOf(Member(answer, "jobId"));
            string kind = StringOf(Member(answer, "kind")) ?? string.Empty;
            if (id == null || !RequestBuilder.JobId.IsMatch(id))
                throw new ApiFailure(accepted.Status, "bad_answer", "The server's answer holds no job id.");

            CommandSpec show = CommandTable.Find("job", "show");
            string last = null;
            int refused = 0;
            using ApiClient client = new ApiClient(baseUri, token, env, timeout);
            try
            {
            while (true)
            {
                await env.Delay(TimeSpan.FromSeconds(1), cancel);
                ApiResponse response;
                try
                {
                    response = await client.SendAsync(new PlannedRequest { Command = show, PathAndQuery = "/v1/jobs/" + id }, cancel);
                    refused = 0;
                }
                catch (ApiFailure e) when (e.Status == 0)
                {
                    // No answer at all. A process that stops itself is gone when it refuses connections, and only then: three refusals in a row (not one blip, and not a timeout, which is
                    // a process that may be alive and busy) of the stop job it was running. Anything else is an unknown, said as one.
                    if (kind.StartsWith("process.", StringComparison.Ordinal) && e.Code == "connection_failed")
                    {
                        if (++refused < 3)
                            continue;
                        env.Error.WriteLine("halcyon-admin: the process did not answer three times in a row: it is stopping or restarting, as job " + Text.Clean(id, 40) + " said it would.");
                        return ExitCodes.Ok;
                    }

                    env.Error.WriteLine("halcyon-admin: lost contact with the process while following job " + Text.Clean(id, 40) + " (" + Text.Clean(e.Code, 40) + "): what became of it is not known. Look with: halcyon-admin job show " + Text.Clean(id, 40));
                    return ExitCodes.Error;
                }

                JsonNode job = ParseObject(response);
                string state = StringOf(Member(job, "state")) ?? string.Empty;
                string progress = Printer.Cell(Member(Member(job, "progress"), "text"));
                string now = state + " " + progress;
                if (now != last)
                {
                    env.Error.WriteLine("halcyon-admin: job " + Text.Clean(id, 40) + ": " + Text.Clean(state, 20) + (progress == "-" ? string.Empty : ": " + progress));
                    last = now;
                }

                if (state != "succeeded" && state != "failed" && state != "cancelled")
                    continue;

                if (json)
                    Printer.Json(env.Out, job);
                else
                    Printer.Table(env.Out, show.View, job);
                if (state == "succeeded")
                    return ExitCodes.Ok;

                JsonNode error = Member(job, "error");
                env.Error.WriteLine("halcyon-admin: the job " + (state == "cancelled" ? "was cancelled" : "failed" + (error == null ? string.Empty : ": " + Printer.Cell(Member(error, "message")))) + ".");
                return ExitCodes.Error;
            }
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                // Ctrl-C stops the following and nothing else: the countdown is the server's, and goes on.
                env.Error.WriteLine("halcyon-admin: interrupted. Job " + Text.Clean(id, 40) + " is not stopped: the countdown continues on the server. To cancel it: halcyon-admin job cancel " + Text.Clean(id, 40)
                    + (kind == "process.shutdown" ? " (or halcyon-admin process cancel-shutdown)" : kind == "process.restart" ? " (or halcyon-admin process cancel-restart)" : string.Empty) + ".");
                return ExitCodes.Interrupted;
            }
        }

        // ---- events tail ----

        /// <summary>
        /// Prints the job event stream, one line per event (or one JSON object per line with <c>--json</c>), at most <c>--max-events</c> of them. Ctrl-C ends it as a success, and so does the server
        /// ending the stream (a revoked token, the process stopping): what was seen is what was asked for.
        /// </summary>
        private static async Task<int> Tail(CliEnvironment env, PlannedRequest plan, ParsedCommandLine line, Uri baseUri, string token, bool json, TimeSpan timeout, CancellationToken cancel, bool logLines = false)
        {
            int max = DefaultMaxEvents;
            if (line.Has("max-events") && (!int.TryParse(line.Value("max-events"), NumberStyles.None, CultureInfo.InvariantCulture, out max) || max < 1 || max > MaxMaxEvents))
                throw new UsageException("--max-events must be a whole number from 1 to " + MaxMaxEvents + ".");
            string lastId = line.Value("last-event-id");
            if (lastId != null && !RequestBuilder.JobId.IsMatch(lastId))
                throw new UsageException("--last-event-id must be an event id like 0a1b2c3d-17.");

            int seen = 0;
            using ApiClient client = new ApiClient(baseUri, token, env, timeout);
            try
            {
                await client.StreamAsync(plan, lastId, sse =>
                {
                    env.Out.WriteLine(Describe(sse, json, logLines));
                    env.Out.Flush();
                    return ++seen < max;
                }, cancel);
                env.Error.WriteLine(seen >= max ? "halcyon-admin: stopped after " + max + " events (--max-events)." : "halcyon-admin: the server ended the stream.");
            }
            catch (OperationCanceledException)
            {
                // Ctrl-C: the tail is over, and nothing was in flight that could have changed anything.
            }
            return ExitCodes.Ok;
        }

        /// <summary>One event as one line, cleaned: a job's change, or a gap (events the server no longer had).</summary>
        private static string Describe(SseEvent sse, bool json, bool logLines = false)
        {
            JsonNode data;
            try
            {
                data = JsonNode.Parse(sse.Data, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false });
            }
            catch (Exception e) when (e is JsonException || e is ArgumentException || e is InvalidOperationException)
            {
                throw new ApiFailure(0, "bad_answer", "An event of the stream is not JSON.");
            }

            if (sse.Name == "gap")
            {
                string missed = Printer.Cell(Member(data, "missed"));
                string what = logLines ? "lines" : "events";
                return json ? new JsonObject { ["event"] = "gap", ["missed"] = missed == "-" ? null : (JsonNode)missed }.ToJsonString() : "(gap) " + (missed == "-" ? "some " + what + " were missed" : missed + " " + what + " were missed");
            }

            if (json)
                return data == null ? "null" : Printer.CleanTree(data).ToJsonString();

            // A log line: when, how bad, what. The text is a line a server logged and may hold anything: it is cleaned, and a line break in it becomes a mark, so one entry is one line here.
            if (logLines)
                            {
                JsonNode text = Member(data, "text");
                string shown = text is JsonValue scalar && scalar.TryGetValue(out string raw) ? Text.Clean(raw, 4000) : Printer.Cell(text);
                return Printer.Cell(Member(data, "time")) + "  " + Printer.Cell(Member(data, "level")) + "  " + shown;
            }

            string progress = Printer.Cell(Member(Member(data, "progress"), "text"));
            return Printer.Cell(Member(data, "jobId")) + "  " + Printer.Cell(Member(data, "state")) + "  " + Printer.Cell(Member(data, "kind")) + "  " + Printer.Cell(Member(data, "target"))
                + (progress == "-" ? string.Empty : "  " + progress);
        }
    }
}
