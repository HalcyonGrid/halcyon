using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The one root the viewer tests trust besides the system's: the certificate authority of the test TLS proxy (Caddy's local CA, ADR 0030). Certificate
    /// validation is <b>never</b> turned off: a certificate is accepted when the system accepts it, or when it chains to a root added here, and everything
    /// else (a wrong name, an expired certificate) still fails. A test that starts a proxy adds its root (<see cref="Add"/>) and removes it when it is done.
    /// </summary>
    internal static class TestTrust
    {
        private static readonly object s_lock = new object();
        private static readonly List<X509Certificate2> s_roots = new List<X509Certificate2>();

        /// <summary>The PEM file of the added roots, for LibreMetaverse's <c>Settings.Security.CaBundlePath</c>; null when none was added.</summary>
        public static string CaBundlePath { get; private set; }

        public static void Add(X509Certificate2 root, string bundlePath)
        {
            lock (s_lock)
            {
                s_roots.Add(root);
                CaBundlePath = bundlePath;
            }
        }

        public static void Clear()
        {
            lock (s_lock)
            {
                s_roots.Clear();
                CaBundlePath = null;
            }
        }

        /// <summary>A handler for an HTTP client of the tests: the system's trust, plus any root added to this class.</summary>
        public static HttpClientHandler Handler()
        {
            return new HttpClientHandler { ServerCertificateCustomValidationCallback = Validate };
        }

        private static bool Validate(HttpRequestMessage request, X509Certificate2 certificate, X509Chain chain, SslPolicyErrors errors)
        {
            if (errors == SslPolicyErrors.None)
                return true;

            X509Certificate2[] roots;
            lock (s_lock)
                roots = s_roots.ToArray();

            // Only the missing trust in the issuer is supplied; a name that does not match, or no certificate, is still refused.
            if (roots.Length == 0 || certificate == null || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != SslPolicyErrors.None)
                return false;

            using (X509Chain own = new X509Chain())
            {
                own.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                foreach (X509Certificate2 root in roots)
                    own.ChainPolicy.CustomTrustStore.Add(root);
                own.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                foreach (X509ChainElement element in chain.ChainElements)
                    own.ChainPolicy.ExtraStore.Add(element.Certificate);
                return own.Build(certificate);
            }
        }
    }
}
