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
    internal static class AdminCli
    {
        public static async Task<int> RunAsync(string[] args, CliEnvironment env, CancellationToken cancel = default)
        {
            try
            {
                return await RunCore(args, env, cancel);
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
                env.Error.WriteLine("halcyon-admin: cancelled.");
                return ExitCodes.Error;
            }
        }

        private static async Task<int> RunCore(string[] args, CliEnvironment env, CancellationToken cancel)
        {
            if (args.Length == 0)
            {
                Help.Top(env.Error);
                return ExitCodes.Usage;
            }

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

            CommandSpec command = line.Command;
            bool json = OutputIsJson(line);
            try
            {
                int seconds = 30;
                if (line.Has("timeout") && (!int.TryParse(line.Value("timeout"), NumberStyles.None, CultureInfo.InvariantCulture, out seconds) || seconds < 1 || seconds > 3600))
                    throw new UsageException("--timeout must be a number of seconds from 1 to 3600.");

                Credentials credentials = new Credentials(env, line);
                PlannedRequest plan = RequestBuilder.Build(command, line, credentials);
                Uri baseUri = credentials.BaseUri();
                string token = command.NeedsToken ? credentials.Token() : null;

                using TokenFile tokenFile = command.IssuesToken && line.Has("token-out") ? TokenFile.Reserve(line.Value("token-out"), line.Has("force")) : null;
                if (command.IssuesToken && line.Has("force") && tokenFile == null)
                    throw new UsageException("--force goes with --token-out.");

                if (command.Destructive && !line.Has("yes") && !Confirm(env, command, line))
                {
                    env.Error.WriteLine("halcyon-admin: not confirmed; nothing was sent.");
                    return ExitCodes.Usage;
                }

                ApiResponse response;
                using (ApiClient client = new ApiClient(baseUri, token, env, TimeSpan.FromSeconds(seconds)))
                    response = await client.SendAsync(plan, cancel);

                return Show(env, command, response, json, tokenFile, plan.Xml);
            }
            catch (ApiFailure e)
            {
                return ReportFailure(env, e, json);
            }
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
        private static bool Confirm(CliEnvironment env, CommandSpec command, ParsedCommandLine line)
        {
            if (!env.InputIsTerminal)
                throw new UsageException(command.Name + " needs --yes when there is no terminal to ask at.");

            string target = line.Positionals.Count > 0 ? " " + CommandLineParser.Safe(string.Join(" ", line.Positionals)) : string.Empty;
            env.Error.Write("About to run \"" + command.Name + target + "\": " + command.Summary.Split(". ")[0].TrimEnd('.') + ". Type yes to go on: ");
            string answer = env.In.ReadLine();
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
                answer = JsonNode.Parse(response.Body);
            }
            catch (JsonException)
            {
                throw new ApiFailure(response.Status, "bad_answer", "The server's answer is not JSON.");
            }

            int exit = ExitCodes.Ok;
            if (command.IssuesToken)
            {
                string token = StringOf((answer as JsonObject)?["token"]);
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
                        string id = (answer as JsonObject)?["details"]?["tokenId"]?.GetValue<string>();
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
            string revocation = (answer as JsonObject)?["revocation"]?.GetValue<string>();
            switch (revocation)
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
