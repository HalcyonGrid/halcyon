using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Halcyon.Admin
{
    /// <summary>A request ready to send: nothing in it was taken on trust from the command line.</summary>
    internal sealed class PlannedRequest
    {
        public CommandSpec Command { get; init; }

        /// <summary>The route's path with its values in, each one checked for its type and escaped, and the query string.</summary>
        public string PathAndQuery { get; init; }

        /// <summary>The JSON body, or null. It may hold a password: it is never printed or logged.</summary>
        public string Body { get; init; }

        public bool Xml { get; init; }

        /// <summary>The <c>Idempotency-Key</c> to send, or null.</summary>
        public string IdempotencyKey { get; init; }
    }

    /// <summary>
    /// Turns a parsed command line into a request. Every value is checked against its type and then built into the path, the query or the body by the one place that does
    /// it: a path value is a UUID, a token identifier, a scope name, a template name or a number and is escaped on top; a query value is escaped; a body is written with a JSON
    /// writer. So an argument cannot reach another route, another parameter or another property by holding a slash, an ampersand, a quote or a line break.
    /// </summary>
    internal static class RequestBuilder
    {
        private static readonly Regex TokenId = new Regex("^[0-9a-fA-F]{32}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex ScopeName = new Regex("^[a-z][a-z0-9_-]{0,31}:[a-z][a-z0-9_-]{0,31}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex TemplateName = new Regex("^[a-z0-9-]{2,32}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex HostName = new Regex("^[A-Za-z0-9._:-]{1,255}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex ContentFile = new Regex("^[A-Za-z0-9_-][A-Za-z0-9._-]{0,199}\\z", RegexOptions.CultureInvariant);
        internal static readonly Regex JobId = new Regex("^[0-9a-f]{8}-[0-9]{1,18}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex Key = new Regex("^[A-Za-z0-9._~-]{8,64}\\z", RegexOptions.CultureInvariant);

        public static PlannedRequest Build(CommandSpec command, ParsedCommandLine line, Credentials credentials)
        {
            ParamSpec[] positional = command.Params.Where(p => p.Positional).ToArray();
            if (line.Positionals.Count < positional.Length)
                throw new UsageException("Missing " + positional[line.Positionals.Count].Arg + ". Usage: " + Help.UsageLine(command));
            if (line.Positionals.Count > positional.Length)
                throw new UsageException("Unexpected argument \"" + CommandLineParser.Safe(line.Positionals[positional.Length]) + "\". Usage: " + Help.UsageLine(command));

            string path = command.Route;
            for (int i = 0; i < positional.Length; i++)
                path = path.Replace("{" + positional[i].Name + "}", Segment(positional[i], line.Positionals[i]), StringComparison.Ordinal);

            List<string> query = new List<string>();
            using MemoryStream bodyBytes = new MemoryStream();
            int bodyProperties = 0;
            using (Utf8JsonWriter body = new Utf8JsonWriter(bodyBytes))
            {
                body.WriteStartObject();
                foreach (ParamSpec param in command.Params.Where(p => !p.Positional))
                {
                    if (param.Type == ParamType.Secret)
                    {
                        // An optional secret (a second-factor code) is in the request only when the command line says where to read it from.
                        if (!param.Required && !line.Has(param.OptionName + "-env") && !line.Has(param.OptionName + "-file"))
                            continue;
                        body.WriteString(param.Name, credentials.Secret(param));
                        bodyProperties++;
                        continue;
                    }

                    List<string> given = line.Options.TryGetValue(param.OptionName, out List<string> values) ? values : null;
                    if (given == null)
                    {
                        if (param.Required)
                            throw new UsageException("Missing --" + param.OptionName + ". Usage: " + Help.UsageLine(command));
                        continue;
                    }

                    if (param.In == ParamIn.Query)
                    {
                        query.Add(Uri.EscapeDataString(param.Name) + "=" + Uri.EscapeDataString(Value(param, given[0])));
                    }
                    else
                    {
                        WriteProperty(body, param, given);
                        bodyProperties++;
                    }
                }
                body.WriteEndObject();
            }

            string key = command.Idempotent ? line.Value("idempotency-key") : null;
            if (key != null && !Key.IsMatch(key))
                throw new UsageException("--idempotency-key must be 8 to 64 characters from letters, digits and . _ ~ -.");

            bool xml = command.CanBeXml && line.Has("xml");
            if (xml)
                query.Add("format=regionxml");

            if (command.NeedsABodyProperty && bodyProperties == 0)
                throw new UsageException("Nothing to change: give at least one option. Usage: " + Help.UsageLine(command));

            string bodyText = command.HasBody ? Encoding.UTF8.GetString(bodyBytes.ToArray()) : null;
            return new PlannedRequest { Command = command, PathAndQuery = path + (query.Count > 0 ? "?" + string.Join("&", query) : string.Empty), Body = bodyText, Xml = xml, IdempotencyKey = key };
        }

        private static string Segment(ParamSpec param, string value)
        {
            string checkedValue = Value(param, value);
            // A colon is part of a scope's name and is fine in a path segment; everything else is escaped.
            return Uri.EscapeDataString(checkedValue).Replace("%3A", ":", StringComparison.Ordinal);
        }

        /// <summary>Checks one value against its type and returns it in the form the API takes.</summary>
        internal static string Value(ParamSpec param, string value)
        {
            switch (param.Type)
            {
                case ParamType.Guid:
                    if (!Guid.TryParseExact(value, "D", out Guid id))
                        throw Bad(param, "must be an id like 123e4567-e89b-12d3-a456-426614174000");
                    return id.ToString("D");
                case ParamType.JobId:
                    if (!JobId.IsMatch(value))
                        throw Bad(param, "must be a job id like 0a1b2c3d-1 (job list shows them)");
                    return value;
                case ParamType.TokenId:
                    if (!TokenId.IsMatch(value))
                        throw Bad(param, "must be the 32 hex characters of a token's identifier (token list shows them), not the token");
                    return value.ToLowerInvariant();
                case ParamType.Scope:
                    if (!ScopeName.IsMatch(value))
                        throw Bad(param, "must be a scope name such as users:read");
                    return value;
                case ParamType.TemplateName:
                    if (!TemplateName.IsMatch(value))
                        throw Bad(param, "must be 2 to 32 lower-case letters, digits and dashes");
                    return value;
                case ParamType.Host:
                    if (!HostName.IsMatch(value))
                        throw Bad(param, "must be a host name or address (letters, digits and . - _ :)");
                    return value;
                case ParamType.Integer:
                    if (!long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number) || number < param.Min || number > param.Max)
                    {
                        string range = param.Min != long.MinValue && param.Max != long.MaxValue ? " from " + param.Min + " to " + param.Max : string.Empty;
                        throw Bad(param, "must be a whole number" + range);
                    }
                    return number.ToString(CultureInfo.InvariantCulture);
                case ParamType.Boolean:
                    if (value != "true" && value != "false")
                        throw Bad(param, "must be true or false");
                    return value;
                case ParamType.OnOff:
                    if (value != "on" && value != "off")
                        throw Bad(param, "must be on or off");
                    return value == "on" ? "true" : "false";
                case ParamType.Number:
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double decimalNumber) || !double.IsFinite(decimalNumber))
                        throw Bad(param, "must be a number such as 12.5");
                    return decimalNumber.ToString("R", CultureInfo.InvariantCulture);
                case ParamType.Vector:
                    return string.Join(",", Components(param, value).Select(n => n.ToString("R", CultureInfo.InvariantCulture)));
                case ParamType.FileName:
                    if (!ContentFile.IsMatch(value) || value.Contains("..", StringComparison.Ordinal) || value.StartsWith('.') || value.EndsWith('.'))
                        throw Bad(param, "must be the name of a file in the process's content folder (archive list shows them): ASCII letters, digits, - _ and . only, never a path");
                    return value;
                case ParamType.DateTime:
                    if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset when))
                        throw Bad(param, "must be a date and time such as 2027-01-01T00:00:00Z");
                    return when.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
                default:
                    if (value.Length > 4096)
                        throw Bad(param, "is too long");
                    return value;
            }
        }

        /// <summary>The three numbers of <c>x,y,z</c>, each finite.</summary>
        private static double[] Components(ParamSpec param, string value)
        {
            string[] parts = value.Split(',');
            double[] numbers = new double[3];
            if (parts.Length != 3)
                throw Bad(param, "must be three numbers separated by commas, such as 128,64.5,25");
            for (int i = 0; i < 3; i++)
            {
                if (!double.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i]) || !double.IsFinite(numbers[i]))
                    throw Bad(param, "must be three numbers separated by commas, such as 128,64.5,25");
            }

            return numbers;
        }

        private static void WriteProperty(Utf8JsonWriter body, ParamSpec param, List<string> values)
        {
            if (param.EmptyIsNull && values[0].Length == 0)
            {
                body.WriteNull(param.Name);
                return;
            }

            switch (param.Type)
            {
                case ParamType.Vector:
                    double[] xyz = Components(param, values[0]);
                    body.WriteStartObject(param.Name);
                    body.WriteNumber("x", xyz[0]);
                    body.WriteNumber("y", xyz[1]);
                    body.WriteNumber("z", xyz[2]);
                    body.WriteEndObject();
                    break;
                case ParamType.Integer:
                    body.WriteNumber(param.Name, long.Parse(Value(param, values[0]), CultureInfo.InvariantCulture));
                    break;
                case ParamType.Boolean:
                case ParamType.OnOff:
                    body.WriteBoolean(param.Name, Value(param, values[0]) == "true");
                    break;
                case ParamType.Number:
                    body.WriteNumber(param.Name, double.Parse(Value(param, values[0]), CultureInfo.InvariantCulture));
                    break;
                case ParamType.Switch:
                    body.WriteBoolean(param.Name, true);
                    break;
                case ParamType.StringList:
                    body.WriteStartArray(param.Name);
                    foreach (string item in values.Where(v => v.Length > 0))
                        body.WriteStringValue(Value(param, item));
                    body.WriteEndArray();
                    break;
                case ParamType.ScopeList:
                    body.WriteStartArray(param.Name);
                    foreach (string scope in values.SelectMany(v => v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Distinct(StringComparer.Ordinal))
                    {
                        if (!ScopeName.IsMatch(scope))
                            throw Bad(param, "must hold scope names such as users:read");
                        body.WriteStringValue(scope);
                    }
                    body.WriteEndArray();
                    break;
                default:
                    body.WriteString(param.Name, Value(param, values[0]));
                    break;
            }
        }

        private static UsageException Bad(ParamSpec param, string what)
        {
            string name = param.Positional ? param.Arg : "--" + param.OptionName;
            return new UsageException(name + " " + what + ".");
        }
    }
}
