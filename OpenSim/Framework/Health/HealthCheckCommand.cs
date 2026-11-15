using System;
using System.Net;
using System.Net.Http;
using System.Threading;

namespace OpenSim.Framework.Health
{
    /// <summary>
    /// <c>--health-check [url]</c>, handled first thing in every executable's Main (ADR 0028). The
    /// container images have no shell, curl or wget, and a container health check runs a command
    /// inside the container, so the executable is its own probe.
    ///
    /// It reads no configuration, opens no database and writes no file. It prints nothing, so no
    /// credential or error text can leak into a log. Exit 0 only when the URL answers 200.
    ///
    /// This file is compiled into Halcyon.Framework and, as a linked file, into Aperture (which does
    /// not reference Halcyon.Framework).
    /// </summary>
    public static class HealthCheckCommand
    {
        public const string Switch = "--health-check";

        public const string UrlVariable = "HALCYON_HEALTHCHECK_URL";

        public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

        /// <summary>True when the command line asks for the probe: <c>--health-check</c> (also <c>-health-check</c>), with an optional URL after it or as <c>=url</c>.</summary>
        public static bool IsRequested(string[] args)
        {
            return args != null && args.Length > 0 && Matches(args[0]);
        }

        private static bool Matches(string argument)
        {
            if (argument == null)
                return false;

            return argument == Switch || argument == "-health-check"
                || argument.StartsWith(Switch + "=", StringComparison.Ordinal)
                || argument.StartsWith("-health-check=", StringComparison.Ordinal);
        }

        /// <returns>The process exit code: 0 healthy, 1 anything else.</returns>
        public static int Run(string[] args)
        {
            try
            {
                string text = UrlFromArguments(args) ?? Environment.GetEnvironmentVariable(UrlVariable);
                return Probe(text, Timeout) ? 0 : 1;
            }
            catch (Exception)
            {
                return 1;
            }
        }

        private static string UrlFromArguments(string[] args)
        {
            string first = args[0];
            int equals = first.IndexOf('=');
            if (equals >= 0)
                return first.Substring(equals + 1);

            return args.Length > 1 ? args[1] : null;
        }

        /// <summary>True when a GET of the URL answers 200 within the timeout. Never throws.</summary>
        public static bool Probe(string text, TimeSpan timeout)
        {
            try
            {
                Uri url;
                if (String.IsNullOrWhiteSpace(text) || !Uri.TryCreate(text.Trim(), UriKind.Absolute, out url))
                    return false;

                if (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps)
                    return false;

                if (!String.IsNullOrEmpty(url.UserInfo))
                    return false;

                using (HttpClientHandler handler = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
                using (HttpClient client = new HttpClient(handler, true) { Timeout = timeout })
                using (CancellationTokenSource cancel = new CancellationTokenSource(timeout))
                using (HttpResponseMessage response = client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel.Token).GetAwaiter().GetResult())
                {
                    return response.StatusCode == HttpStatusCode.OK;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
