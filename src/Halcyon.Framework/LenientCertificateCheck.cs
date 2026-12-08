using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace Halcyon.Framework
{
    /// <summary>
    /// The certificate check a request to an outside server has always had in a region process: a self-signed certificate is accepted, any other chain error refuses it. It used to be the script HTTP module's
    /// <b>process-wide</b> <c>ServicePointManager.ServerCertificateValidationCallback</c>, and an <see cref="HttpWebRequest"/> made while one is set is not sent through the runtime's shared client but through
    /// one of its own, so every call between regions and to the grid services opened a connection each (handoff brief 123 item G5). The check is now set on the one request that needs it, with
    /// <see cref="Apply"/>, and the calls that need none (the interregion calls, which are <c>http</c> on a private network) share connections. <c>InterregionSendersGuardTests</c> fails the build when
    /// anything in src/ sets the global callback again.
    /// </summary>
    public static class LenientCertificateCheck
    {
        /// <summary>Sets the check on <paramref name="request"/> only. A request with a callback of its own is not pooled, as before.</summary>
        /// <param name="verify">False: every certificate is accepted (<c>HTTP_VERIFY_CERT</c> FALSE).</param>
        public static void Apply(HttpWebRequest request, bool verify = true)
        {
            request.ServerCertificateValidationCallback = verify ? Validate : AcceptAll;
        }

        private static bool AcceptAll(object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors sslPolicyErrors)
        {
            return true;
        }

        /// <summary>The validator of the script HTTP module, as it was.</summary>
        public static bool Validate(object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors sslPolicyErrors)
        {
            // If the certificate is a valid, signed certificate, it is accepted.
            if (sslPolicyErrors == SslPolicyErrors.None)
                return true;

            // Otherwise look at each error of the chain to find the cause.
            if ((sslPolicyErrors & SslPolicyErrors.RemoteCertificateChainErrors) != 0)
            {
                if (chain != null && chain.ChainStatus != null)
                {
                    foreach (X509ChainStatus status in chain.ChainStatus)
                    {
                        // A self-signed certificate with an untrusted root is accepted.
                        if (certificate.Subject == certificate.Issuer && status.Status == X509ChainStatusFlags.UntrustedRoot)
                            continue;

                        // Any other error in the chain refuses the certificate.
                        if (status.Status != X509ChainStatusFlags.NoError)
                            return false;
                    }
                }

                // The only errors left are untrusted roots of self-signed certificates.
                return true;
            }

            // Any other error (a name that does not match, no certificate) refuses it.
            return false;
        }
    }
}
