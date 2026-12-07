// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Halcyon.Region.CoreModules.Scripting.HttpRequest
{
    /// <summary>Why a request did not start: the status an <c>http_response</c> carries when the script asked for the extended error (<c>HTTP_EXTENDED_ERROR</c>), its short title and what was wrong.</summary>
    public sealed class HttpFailure
    {
        public HttpFailure(int status, string title, string detail)
        {
            Status = status;
            Title = title;
            Detail = detail;
        }

        public int Status { get; }
        public string Title { get; }
        public string Detail { get; }
    }

    /// <summary>
    /// The options list of <c>llHTTPRequest</c>, read as a pure function of the list (handoff brief 123 item B1). The options that were always there (<c>HTTP_METHOD</c>, <c>HTTP_MIMETYPE</c>,
    /// <c>HTTP_BODY_MAXLENGTH</c>, <c>HTTP_VERIFY_CERT</c>, <c>HTTP_VERBOSE_THROTTLE</c>, <c>HTTP_CUSTOM_HEADER</c>, <c>HTTP_PRAGMA_NO_CACHE</c>) are read as they were; <c>HTTP_USER_AGENT</c> adds to the agent the
    /// region sends, <c>HTTP_ACCEPT</c> names the media types the script takes (and the response is held to them), and <c>HTTP_EXTENDED_ERROR</c> asks that a request that fails to start is answered by an
    /// <c>http_response</c> with a status and a problem-details body, where it used to return the null key.
    /// </summary>
    public sealed class HttpRequestOptions
    {
        public const int KeyMethod = 0, KeyMimeType = 1, KeyBodyMaxLength = 2, KeyVerifyCert = 3, KeyVerboseThrottle = 4, KeyCustomHeader = 5, KeyPragmaNoCache = 6, KeyUserAgent = 7, KeyAccept = 8, KeyExtendedError = 9;

        /// <summary>The most a script's agent text may be: the wiki's limit on the combined custom headers.</summary>
        public const int MaxUserAgentLength = 4096;

        public string Method;
        public string MimeType;
        public int? BodyMaxLength;
        public bool? VerifyCert;
        public bool? VerboseThrottle;

        /// <summary>The media ranges of <c>HTTP_ACCEPT</c>, in the order the script gave them. Empty: the script took no position and any type is passed back, as it always was.</summary>
        public readonly List<string> Accept = new List<string>();

        public bool ExtendedError;

        /// <summary>The first thing wrong with the list, or null. A request with a failure does not start.</summary>
        public HttpFailure Failure;

        // A media range: type/subtype, or type/*, or */*, and parameters (charset, q) that are tokens or quoted strings, and nothing a header could be split by.
        private const string Token = @"[A-Za-z0-9!#$&^_.+\-]+";
        private static readonly Regex MediaRange = new Regex(
            @"^\s*(?:\*/\*|" + Token + @"/(?:\*|" + Token + @"))\s*(?:;\s*" + Token + @"\s*=\s*(?:""[^""\r\n\\]*""|" + Token + @")\s*)*$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>Whether a script's own <c>HTTP_CUSTOM_HEADER</c> may set this header: not the content type (<c>HTTP_MIMETYPE</c> does) and not the region's own <c>X-SecondLife-*</c> ones.</summary>
        public static bool ScriptCanChangeHeader(string key)
        {
            string targetKey = key.ToLowerInvariant();
            if (targetKey == "content-type")
                return false;
            // User-Agent is allowed: Second Life lets a script append text to it by custom header, and HTTP_USER_AGENT does the same without it.
            return !targetKey.StartsWith("x-secondlife", StringComparison.Ordinal);
        }

        /// <summary>Whether the list asks for the extended error: <c>HTTP_EXTENDED_ERROR</c> with a value that is not 0, wherever it stands among the pairs (a custom header takes three entries).</summary>
        public static bool ExtendedErrorRequested(string[] parms)
        {
            if (parms == null)
                return false;
            int i = 0;
            while (i < parms.Length)
            {
                if (!int.TryParse(parms[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int key))
                {
                    i += 2;
                    continue;
                }
                if (key == KeyExtendedError)
                    return i + 1 < parms.Length && int.TryParse(parms[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int on) && on != 0;
                i += key == KeyCustomHeader ? 3 : 2;
            }
            return false;
        }

        /// <summary>
        /// Reads the list. <paramref name="headers"/> is the header set the request will send: custom headers, the no-cache pragma, the accept types and the added agent are put into it as they are read.
        /// Reading stops at the first failure, but the extended error flag is found first so a failure is answered the way the script asked.
        /// </summary>
        public static HttpRequestOptions Parse(string[] parms, Dictionary<string, string> headers)
        {
            HttpRequestOptions o = new HttpRequestOptions();
            o.ExtendedError = ExtendedErrorRequested(parms);

            int i = 0;
            while (i < parms.Length)
            {
                if (!int.TryParse(parms[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int key))
                    return o.Fail(472, "Parameter error", "an option is not a number");
                i++;
                if (i >= parms.Length)
                    return o.Fail(472, "Parameter error", "option " + key + " has no value");

                switch (key)
                {
                    case KeyMethod:
                        o.Method = parms[i++];
                        break;

                    case KeyMimeType:
                        o.MimeType = parms[i++];
                        break;

                    case KeyBodyMaxLength:
                        if (!int.TryParse(parms[i++], NumberStyles.Integer, CultureInfo.InvariantCulture, out int max))
                            return o.Fail(472, "Parameter error", "HTTP_BODY_MAXLENGTH is not an integer");
                        o.BodyMaxLength = max;
                        break;

                    case KeyVerifyCert:
                        // A value that is not an integer fails the request: it must not be read as "off" (a certificate check is not switched off by a typo).
                        if (!int.TryParse(parms[i++], NumberStyles.Integer, CultureInfo.InvariantCulture, out int verify))
                            return o.Fail(472, "Parameter error", "HTTP_VERIFY_CERT is not an integer");
                        o.VerifyCert = verify != 0;
                        break;

                    case KeyVerboseThrottle:
                        if (!int.TryParse(parms[i++], NumberStyles.Integer, CultureInfo.InvariantCulture, out int verbose))
                            return o.Fail(472, "Parameter error", "HTTP_VERBOSE_THROTTLE is not an integer");
                        o.VerboseThrottle = verbose != 0;
                        break;

                    case KeyCustomHeader:
                        {
                            string name = parms[i++];
                            if (i >= parms.Length)
                                return o.Fail(472, "Parameter error", "HTTP_CUSTOM_HEADER has no value");
                            string value = parms[i++];
                            if (!ScriptCanChangeHeader(name))
                            {
                                // The script is not allowed to set it. Left out, as it always was, unless the script asked for the extended error, which says so.
                                if (o.ExtendedError)
                                    return o.Fail(473, "Header not allowed", "the header " + name + " is set by the region");
                                break;
                            }
                            if (headers.ContainsKey(name))
                                headers[name] += ", " + value;   // as Second Life does: a repeated header adds after a comma and a space
                            else
                                headers.Add(name, value);
                            break;
                        }

                    case KeyPragmaNoCache:
                        if (!int.TryParse(parms[i++], NumberStyles.Integer, CultureInfo.InvariantCulture, out int noCache))
                            return o.Fail(472, "Parameter error", "HTTP_PRAGMA_NO_CACHE is not an integer");
                        if (noCache != 0)
                            headers["Pragma"] = "no-cache";
                        else
                            headers.Remove("Pragma");
                        break;

                    case KeyUserAgent:
                        {
                            string agent = parms[i++];
                            if (agent.Length > MaxUserAgentLength || agent.Any(c => c < ' ' || c == '\u007f'))
                                return o.Fail(472, "Parameter error", "HTTP_USER_AGENT is too long or holds a control character");
                            // Added after the agent the region sends (Halcyon LSL/x (Mozilla Compatible)), as the wiki has it; a space is allowed, the header takes it.
                            if (agent.Length > 0)
                                headers["User-Agent"] = headers.TryGetValue("User-Agent", out string present) && present.Length > 0 ? present + " " + agent : agent;
                            break;
                        }

                    case KeyAccept:
                        {
                            string range = parms[i++];
                            if (!MediaRange.IsMatch(range))
                                return o.Fail(415, "Unsupported media type", "HTTP_ACCEPT is not a media type");
                            o.Accept.Add(range.Trim());
                            headers["Accept"] = string.Join(", ", o.Accept);
                            break;
                        }

                    case KeyExtendedError:
                        i++;   // read above, by ExtendedErrorRequested
                        break;

                    default:
                        return o.Fail(472, "Parameter error", "option " + key + " is not one llHTTPRequest takes");
                }
            }
            return o;
        }

        private HttpRequestOptions Fail(int status, string title, string detail)
        {
            Failure = new HttpFailure(status, title, detail);
            return this;
        }

        /// <summary>The body of a failed request's <c>http_response</c> under <c>HTTP_EXTENDED_ERROR</c>: a problem-details document (RFC 7807) with the status, the title and the detail.</summary>
        public static string ProblemDetails(HttpFailure failure)
        {
            return JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["type"] = "about:blank",
                ["title"] = failure.Title,
                ["detail"] = failure.Detail,
                ["status"] = failure.Status,
            });
        }

        /// <summary>
        /// Whether a response of this content type is one the script accepted: its media type (the text before any parameter, without regard to case) is named by one of the ranges, or the range is
        /// <c>*/*</c>, or <c>type/*</c> and the type agrees. A response with no content type is not accepted, since the script said what it takes.
        /// </summary>
        public static bool AcceptsContentType(IReadOnlyList<string> accept, string contentType)
        {
            string media = MediaType(contentType);
            if (media.Length == 0)
                return false;
            foreach (string range in accept)
            {
                string wanted = MediaType(range);
                if (wanted == "*/*" || wanted == media)
                    return true;
                if (wanted.EndsWith("/*", StringComparison.Ordinal) && media.StartsWith(wanted.Substring(0, wanted.Length - 1), StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        private static string MediaType(string headerValue)
        {
            if (headerValue == null)
                return string.Empty;
            int semicolon = headerValue.IndexOf(';');
            return (semicolon < 0 ? headerValue : headerValue.Substring(0, semicolon)).Trim().ToLowerInvariant();
        }
    }
}
