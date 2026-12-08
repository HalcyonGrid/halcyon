using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace Halcyon.Framework
{
    /// <summary>
    /// The certificate check of a request to an outside server in a region process (a script's <c>llHTTPRequest</c>, <c>llSendRemoteData</c>, the external groups service, image URLs, the archive reader, voice,
    /// the concierge). A request that verifies accepts only a certificate the system validates, <see cref="SslPolicyErrors.None"/>: a self-signed certificate is refused like any other the system does not trust,
    /// and there is no other exception. Only <c>HTTP_VERIFY_CERT</c> FALSE (<c>verify</c> false) accepts every certificate.
    /// <para>
    /// The callback is set on the one request, with <see cref="Apply"/>, and it is the runtime's own validation and nothing more; it is a callback, rather than none at all, for the connections' sake. An
    /// <see cref="HttpWebRequest"/> with no callback is sent through the runtime's one cached client, and the first request of the process to be sent that way fixes the settings (time-outs, proxy, redirects) the
    /// cached client has: a request with other settings gets a client of its own and shares nothing, and a script request that came first would take the cached client from the grid services' plain
    /// <see cref="HttpWebRequest"/> calls (handoff brief 123 item G5). A request with a callback has a client of its own, as these requests always had, and leaves the cached client to the calls that share it.
    /// </para>
    /// <para>
    /// It used to be the script HTTP module's <b>process-wide</b> <c>ServicePointManager.ServerCertificateValidationCallback</c>, which took every request of the process out of the shared client.
    /// <c>InterregionSendersGuardTests</c> fails the build when anything in src/ sets the global callback again, or sets a request's callback anywhere but here.
    /// </para>
    /// </summary>
    public static class OutsideCertificateCheck
    {
        /// <summary>Sets the check on <paramref name="request"/> only.</summary>
        /// <param name="verify">True (the default): only a certificate the system validates is accepted. False: every certificate is accepted (<c>HTTP_VERIFY_CERT</c> FALSE).</param>
        public static void Apply(HttpWebRequest request, bool verify = true)
        {
            request.ServerCertificateValidationCallback = verify ? Validate : AcceptAll;
        }

        /// <summary>The runtime's own validation, as a callback: the certificate is accepted when the system finds no error with it and with the name it was asked for. Nothing else is.</summary>
        public static bool Validate(object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors sslPolicyErrors)
        {
            return sslPolicyErrors == SslPolicyErrors.None;
        }

        private static bool AcceptAll(object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors sslPolicyErrors)
        {
            return true;
        }
    }
}
