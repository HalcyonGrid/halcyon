using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.Admin
{
    /// <summary>
    /// The tool: parse, build the request, resolve the address and the token, ask for confirmation, send, print, and turn the outcome into an exit code
    /// (<see cref="ExitCodes"/>). The one place that sends a request, prints an error and decides an exit code, so a command group is one more block of the command table.
    /// </summary>
    internal static partial class AdminCli
    {
        public static async Task<int> RunAsync(string[] args, CliEnvironment env, CancellationToken cancel = default)
        {
            RunState state = new RunState();
            try
            {
                return await RunCore(args, env, cancel, state);
            }
            catch (UsageException e)
            {
                env.Error.WriteLine("halcyon-admin: " + e.Message);
                return ExitCodes.Usage;
            }
            catch (ApiFailure e)
            {
                return ReportFailure(env, e, json: false);
            }
            catch (OperationCanceledException)
            {
                if (!state.Sent)
                {
                    env.Error.WriteLine("halcyon-admin: interrupted; nothing was sent.");
                    return ExitCodes.Interrupted;
                }

                env.Error.WriteLine("halcyon-admin: interrupted while the request was in flight; the server may have carried it out. Look before you repeat it.");
                return ExitCodes.Error;
            }
            catch (Exception e)
            {
                // The last resort: the type of what went wrong and nothing it says (an exception's text may quote what a server or a file held).
                env.Error.WriteLine("halcyon-admin: unexpected_error: " + Text.Clean(e.GetType().Name, 80) + ".");
                return ExitCodes.Error;
            }
        }

        /// <summary>What has happened so far, for the exit code of an interruption: a request that was sent may have been carried out.</summary>
        private sealed class RunState
        {
            public bool Sent { get; set; }
        }

        private static async Task<int> RunCore(string[] args, CliEnvironment env, CancellationToken cancel, RunState state)
        {
            if (args.Length == 0)
            {
                Help.Top(env.Error);
                return ExitCodes.Usage;
            }

            // The one command that is not a request to the API: it works on the database and the files of a grid that does not exist yet (ADR 0020 point 5).
            if (GridInitCommand.IsRequested(args, out IReadOnlyList<string> gridInitArguments))
                return GridInitCommand.Run(gridInitArguments, env, cancel);

            ParsedCommandLine line = CommandLineParser.Parse(args);
            if (line.Version)
            {
                env.Out.WriteLine("halcyon-admin " + Help.Version);
                return ExitCodes.Ok;
            }
            if (line.Help)
            {
                if (line.Command != null)
                    Help.Command(env.Out, line.Command);
                else if (line.Group != null)
                    Help.Group(env.Out, line.Group);
                else
                    Help.Top(env.Out);
                return ExitCodes.Ok;
            }

            if (line.Command.Fanout && line.Has("all"))
                return await RunAll(line, env, cancel, state);
            if (line.Has("urls"))
                throw new UsageException("--urls goes with --all.");
            return await RunOne(line, env, cancel, state);
        }

        /// <summary>One command against one address: build, confirm, send, print.</summary>
        private static async Task<int> RunOne(ParsedCommandLine line, CliEnvironment env, CancellationToken cancel, RunState state)
        {
            CommandSpec command = line.Command;
            bool json = OutputIsJson(line);
            try
            {
                if (command.Fanout && line.Value("confirm") == "all")
                    throw new UsageException("--confirm all goes with --all: a process's confirmation is its own name (process info shows it).");

                int seconds = 30;
                if (line.Has("timeout") && (!int.TryParse(line.Value("timeout"), NumberStyles.None, CultureInfo.InvariantCulture, out seconds) || seconds < 1 || seconds > 3600))
                    throw new UsageException("--timeout must be a number of seconds from 1 to 3600.");

                Credentials credentials = new Credentials(env, line, cancel);

                // An account given by name becomes its id first (a search, which changes nothing), so that a name nobody has is refused before a password is asked for.
                ResolvedLine resolved = await AccountNames.ResolveAsync(line, credentials, env, TimeSpan.FromSeconds(seconds), cancel);
                line = resolved.Line;
                PlannedRequest plan = RequestBuilder.Build(command, line, credentials);
                Uri baseUri = credentials.BaseUri();
                string token = command.NeedsToken ? credentials.Token() : null;

                using TokenFile tokenFile = command.IssuesToken && line.Has("token-out") ? TokenFile.Reserve(line.Value("token-out"), line.Has("force")) : null;
                if (command.IssuesToken && line.Has("force") && tokenFile == null)
                    throw new UsageException("--force goes with --token-out.");

                if (command.Destructive && !line.Has("yes") && !await Confirm(env, command, resolved, cancel))
                {
                    env.Error.WriteLine("halcyon-admin: not confirmed; nothing was sent.");
                    return ExitCodes.Usage;
                }

                if (command.KeepStoppedOption && line.Has("keep-stopped"))
                {
                    if (line.Has("dry-run"))
                        throw new UsageException("--dry-run changes nothing, so it cannot also --keep-stopped.");
                    if (string.IsNullOrWhiteSpace(line.Value("definitions-url")))
                        throw new UsageException("--keep-stopped needs --definitions-url: the address of the admin API that serves the region definitions (the user server), because the flag that keeps a region offline is part of the region's definition.");
                }

                state.Sent = true;
                if (command.Streams)
                    return await Tail(env, plan, line, baseUri, token, json, TimeSpan.FromSeconds(seconds), cancel, command.LogLines);

                ApiResponse response;
                using (ApiClient client = new ApiClient(baseUri, token, env, TimeSpan.FromSeconds(seconds)))
                {
                    try
                    {
                        response = await client.SendAsync(plan, cancel);
                    }
                    catch (ApiFailure e) when (command.IssuesToken && e.Code == "second_factor_required" && !HasCode(plan))
                    {
                        // The password was right and the account has a second factor. With a terminal the code is asked for here, without echo, and the same request goes once more with it (the password is not
                        // asked again); never a second time, so a wrong code is a refusal and not a loop of guesses. With none, the refusal says how to give it.
                        string typed = env.ReadSecret("Code: ", cancel)?.Trim();
                        if (string.IsNullOrEmpty(typed))
                        {
                            env.Error.WriteLine("halcyon-admin: this account has a second factor: give the code with --code-env VAR or --code-file FILE (a recovery code works too).");
                            throw;
                        }

                        plan = WithCode(plan, typed);
                        response = await client.SendAsync(plan, cancel);
                    }
                }

                // --keep-stopped: only once the stop was accepted (a wrong confirm, an unknown region or a busy one is refused above and the definition is left alone).
                if (command.KeepStoppedOption && line.Has("keep-stopped"))
                {
                    try
                    {
                        await DisableDefinition(env, line, credentials, token, TimeSpan.FromSeconds(seconds), cancel);
                    }
                    catch (ApiFailure e)
                    {
                        env.Error.WriteLine("halcyon-admin: the region's stop was accepted, but its definition could not be disabled, so it will come back when the process restarts. Disable it with: region update ID --enabled false.");
                        return ReportFailure(env, e, json);
                    }
                }

                int code = Show(env, command, response, json, tokenFile, plan.Xml);
                if (command.Note != null && code == ExitCodes.Ok)
                    env.Error.WriteLine("halcyon-admin: note: " + command.Note);
                if (response.Replayed)
                    env.Error.WriteLine("halcyon-admin: note: the server had already answered this --idempotency-key; this is its first answer and nothing ran again.");
                if (command.StartsJob && line.Has("wait") && response.Status == 202 && code == ExitCodes.Ok)
                    code = await Follow(env, response, baseUri, token, json, TimeSpan.FromSeconds(seconds), cancel);
                return code;
            }
            catch (ApiFailure e)
            {
                return ReportFailure(env, e, json);
            }
        }

        private static bool HasCode(PlannedRequest plan)
        {
            return plan.Body != null && JsonNode.Parse(plan.Body) is JsonObject body && body.ContainsKey("code");
        }

        /// <summary>The same request with <c>code</c> in its body. The body is patched, not built again, so that nothing else (the password above all) is read or asked for a second time.</summary>
        private static PlannedRequest WithCode(PlannedRequest plan, string code)
        {
            JsonObject body = (JsonObject)JsonNode.Parse(plan.Body);
            body["code"] = code;
            return new PlannedRequest { Command = plan.Command, PathAndQuery = plan.PathAndQuery, Body = body.ToJsonString(), Xml = plan.Xml, IdempotencyKey = plan.IdempotencyKey };
        }

        /// <summary>
        /// <c>running-region stop --keep-stopped</c>: once the stop has been accepted, the region's definition is set to <c>enabled: false</c> (a different route on a different address: the definitions are the user
        /// server's), so a process that restarts starts without it. A stop that is refused leaves the definition alone; a definition that cannot be changed is said, and the stop stands.
        /// </summary>
        private static async Task DisableDefinition(CliEnvironment env, ParsedCommandLine line, Credentials credentials, string token, TimeSpan timeout, CancellationToken cancel)
        {
            string address = line.Value("definitions-url");
            if (string.IsNullOrWhiteSpace(address))
                throw new UsageException("--keep-stopped needs --definitions-url: the address of the admin API that serves the region definitions (the user server), because the flag that keeps a region offline is part of the region's definition.");

            Uri definitions = credentials.BaseUri(address.Trim());
            CommandSpec update = CommandTable.Find("region", "update");
            ParsedCommandLine updateLine = new ParsedCommandLine
            {
                Command = update,
                Options = new Dictionary<string, List<string>> { ["enabled"] = new List<string> { "false" } },
                Positionals = new[] { line.Positionals[0] },
            };
            PlannedRequest plan = RequestBuilder.Build(update, updateLine, credentials);
            using (ApiClient client = new ApiClient(definitions, token, env, timeout))
                await client.SendAsync(plan, cancel);
            env.Error.WriteLine("halcyon-admin: the region's definition is disabled, so it stays offline across a restart.");
        }

        private static bool OutputIsJson(ParsedCommandLine line)
        {
            string output = line.Value("output");
            if (output != null && output != "json" && output != "table")
                throw new UsageException("--output must be json or table.");
            if (line.Has("json") && output == "table")
                throw new UsageException("--json and --output table contradict each other.");
            return line.Has("json") || output == "json";
        }

        /// <summary>Asks at the terminal; with none, refuses (a script must say --yes).</summary>
        private static async Task<bool> Confirm(CliEnvironment env, CommandSpec command, ResolvedLine resolved, CancellationToken cancel)
        {
            if (!env.InputIsTerminal)
                throw new UsageException(command.Name + " needs --yes when there is no terminal to ask at.");

            // An account that was given by name is named in the question with its id, so that what is about to be done to whom is read before "yes" is typed.
            ParsedCommandLine line = resolved.Line;
            string target = resolved.Accounts.Count > 0 ? " " + resolved.Describe() : line.Positionals.Count > 0 ? " " + CommandLineParser.Safe(string.Join(" ", line.Positionals)) : string.Empty;
            env.Error.Write("About to run \"" + command.Name + target + "\": " + command.Summary.Split(". ")[0].TrimEnd('.') + ". Type yes to go on: ");
            string answer = await env.In.ReadLineAsync(cancel).AsTask().WaitAsync(cancel);
            return string.Equals(answer?.Trim(), "yes", StringComparison.OrdinalIgnoreCase);
        }

        private static int Show(CliEnvironment env, CommandSpec command, ApiResponse response, bool json, TokenFile tokenFile, bool xml)
        {
            if (xml)
            {
                env.Out.Write(Text.Clean(response.Body, 0, keepLineBreaks: true));
                env.Out.WriteLine();
                return ExitCodes.Ok;
            }

            JsonNode answer;
            try
            {
                answer = JsonNode.Parse(response.Body, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false });
            }
            catch (Exception e) when (e is JsonException || e is ArgumentException || e is InvalidOperationException)
            {
                // Not JSON, nested too deep, or a name given twice (which the node parser refuses).
                throw new ApiFailure(response.Status, "bad_answer", "The server's answer is not JSON of the shape the API sends.");
            }

            if (answer is not JsonObject root)
                throw new ApiFailure(response.Status, "bad_answer", "The server's answer is not a JSON object.");
            if (!command.IssuesToken)
                CheckShape(response.Status, command.View, root);

            int exit = ExitCodes.Ok;
            if (command.IssuesToken)
            {
                string token = StringOf(Member(answer, "token"));
                if (string.IsNullOrEmpty(token))
                    throw new ApiFailure(response.Status, "bad_answer", "The server's answer holds no token.");
                if (!Credentials.IsToken(token))
                    throw new ApiFailure(response.Status, "bad_answer", "The server's answer holds something that is not a token; it is neither printed nor written.");

                if (tokenFile != null)
                {
                    try
                    {
                        tokenFile.Complete(token);
                    }
                    catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException)
                    {
                        string id = StringOf(Member(Member(answer, "details"), "tokenId"));
                        env.Error.WriteLine("halcyon-admin: the token was issued but could not be written (" + Text.Clean(e.GetType().Name, 60) + "). It is lost: revoke it with halcyon-admin token revoke " + Text.Clean(id, 40) + ".");
                        return ExitCodes.Error;
                    }
                    ((JsonObject)answer)["token"] = "[written to the file given to --token-out]";
                    env.Error.WriteLine("halcyon-admin: the token is in " + Text.Clean(tokenFile.Path, 200) + " (read by you alone, where the system keeps modes). It is shown nowhere else.");
                }

                if (json)
                {
                    Printer.Json(env.Out, answer);
                }
                else
                {
                    // Standard output is the token alone, so that $(halcyon-admin login ...) is the token; the rest goes to standard error.
                    if (tokenFile == null)
                    {
                        env.Out.WriteLine(token);
                        env.Error.WriteLine("halcyon-admin: this token is shown once; nothing keeps it.");
                    }
                    Printer.Table(env.Error, command.View, answer);
                }

                if (tokenFile == null && env.OutputIsTerminal)
                    env.Error.WriteLine("halcyon-admin: tip: this token is now on your screen and in its scrollback. --token-out FILE keeps it off both (a file only you can read).");
                return exit;
            }

            if (json)
                Printer.Json(env.Out, answer);
            else
                Printer.Table(env.Out, command.View, answer);

            return Outcome(env, answer);
        }

        /// <summary>
        /// An answer that says what happened to the account's tokens is held to it: <c>failed</c> is a change made whose revocation did not happen, which is an error;
        /// <c>recorded</c> is applied within seconds and said so. The field is the server's own word (<c>applied</c>, <c>recorded</c>, <c>failed</c>, <c>no_store</c>, <c>not_needed</c>).
        /// </summary>
        private static int Outcome(CliEnvironment env, JsonNode answer)
        {
            JsonNode word = Member(answer, "revocation");
            if (word != null && StringOf(word) == null)
            {
                // The field is there and is not a word: the table showed what the server sent, and it is not known whether the account's tokens were revoked.
                env.Error.WriteLine("halcyon-admin: bad_answer: the server's revocation field is not one of its words, so it is not known whether the account's tokens were revoked. Check with halcyon-admin token list --user <the account's id>.");
                return ExitCodes.Error;
            }

            switch (StringOf(word))
            {
                case "failed":
                    env.Error.WriteLine("halcyon-admin: the change was made, but the account's tokens were NOT revoked and still work. Revoke them: halcyon-admin token revoke-all --user <the account's id>.");
                    return ExitCodes.Error;
                case "recorded":
                    env.Error.WriteLine("halcyon-admin: the token store was away; the revocation is recorded and applied within seconds. Until then the old tokens still work.");
                    return ExitCodes.Ok;
                case "no_store":
                    env.Error.WriteLine("halcyon-admin: this process has no token store, so nothing was revoked here.");
                    return ExitCodes.Ok;
                default:
                    return ExitCodes.Ok;
            }
        }

        /// <summary>A member of an object, or null when the node is not an object or has no such member (a server may send any type).</summary>
        private static JsonNode Member(JsonNode node, string name)
        {
            return node is JsonObject obj && obj.TryGetPropertyValue(name, out JsonNode value) ? value : null;
        }

        /// <summary>Held before anything is printed: a list answer whose list is not a list, or a record whose nested record is not an object, is a bad answer and not a table of nothing.</summary>
        private static void CheckShape(int status, ViewSpec view, JsonObject answer)
        {
            JsonNode subject = answer;
            if (view.Path != null)
            {
                subject = Member(answer, view.Path);
                if (subject is not JsonObject)
                    throw new ApiFailure(status, "bad_answer", "The server's answer lacks the object \"" + view.Path + "\".");
            }

            if (view.List != null && Member(subject, view.List) is not JsonArray)
                throw new ApiFailure(status, "bad_answer", "The server's answer lacks the list \"" + view.List + "\".");
        }

        /// <summary>A node as a string, or null when it is absent or not a JSON string (a server may send any type).</summary>
        private static string StringOf(JsonNode node)
        {
            return node is JsonValue value && value.TryGetValue(out string text) ? text : null;
        }

        private static int ReportFailure(CliEnvironment env, ApiFailure failure, bool json)
        {
            if (json)
            {
                env.Error.WriteLine(new JsonObject { ["error"] = failure.Code, ["message"] = failure.Message }.ToJsonString());
            }
            else
            {
                env.Error.WriteLine("halcyon-admin: " + failure.Code + ": " + failure.Message + (failure.Status > 0 ? " (HTTP " + failure.Status + ")" : string.Empty));
            }
            return failure.ExitCode;
        }
    }
}
