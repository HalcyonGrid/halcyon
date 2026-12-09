using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data.MySQL;

namespace Halcyon.Framework.Communications.Services
{
    /// <summary>
    /// What the user server knows of the terms (ADR 0051 decision 8, brief 123 item C2): where they are asked (<c>[Terms] require</c>), the version in force now, whether an account has accepted it, the record of an
    /// acceptance, and the <c>message</c> of a <c>tos</c> answer. The version is read at each use through the supplied function (the row <c>terms_version</c> through the shared cache, or the configured one), so a change
    /// made through the admin API holds on every copy within the cache. <b>With <c>require</c> not empty and no version the object is not made</b>: an acceptance must name what was accepted, so the user server does not start.
    /// </summary>
    public sealed class AccountTerms
    {
        /// <summary>The words said when no address is known: a plain sentence the viewer shows as text.</summary>
        public const string PlainMessage = "Please read and accept the terms of use of this grid. Ask the grid's operator where to find them.";

        private readonly AccountTermsStore m_store;
        private readonly Func<string> m_version;
        private readonly string m_address;
        private readonly string m_loginMessage;

        /// <param name="store">The table of acceptances.</param>
        /// <param name="require"><c>signup</c> and <c>login</c>, either, both or neither (<see cref="TermsRules.NormaliseRequire"/>).</param>
        /// <param name="version">The version in force now, or null when there is none.</param>
        /// <param name="address">The terms page's address (<see cref="GridPagesUrls.TermsAddress"/>), or null when there is none.</param>
        /// <param name="loginMessage">The operator's own message for a <c>tos</c> answer, replacing the address; null or empty for none.</param>
        /// <exception cref="InvalidOperationException"><paramref name="require"/> is not empty and there is no version; the message names the keys and quotes nothing.</exception>
        public AccountTerms(AccountTermsStore store, IEnumerable<string> require, Func<string> version, string address, string loginMessage)
        {
            m_store = store ?? throw new ArgumentNullException(nameof(store));
            m_version = version ?? throw new ArgumentNullException(nameof(version));
            Require = TermsRules.NormaliseRequire(require ?? Array.Empty<string>());
            m_address = String.IsNullOrWhiteSpace(address) ? null : address.Trim();
            m_loginMessage = String.IsNullOrWhiteSpace(loginMessage) ? null : loginMessage;

            if (Require.Count > 0 && Version == null)
            {
                throw new InvalidOperationException("[Terms] require is set, but there is no terms version: set [Terms] version (1 to " + TermsRules.MaximumVersionLength
                    + " letters, digits, dots, dashes and underscores; a date is a good one), or the version with halcyon-admin grid set-terms. An acceptance must name what was accepted.");
            }
        }

        /// <summary>Where the terms are asked, normalised: <c>signup</c> and <c>login</c> in that order.</summary>
        public IReadOnlyList<string> Require { get; }

        /// <summary>True when sign-up asks for the terms.</summary>
        public bool AtSignUp
        {
            get { return Require.Contains(TermsRules.SignUp); }
        }

        /// <summary>True when the login asks for the terms.</summary>
        public bool AtLogin
        {
            get { return Require.Contains(TermsRules.Login); }
        }

        /// <summary>The version in force now, or null when there is none (an acceptance needs one).</summary>
        public string Version
        {
            get
            {
                string version = m_version();
                return TermsRules.IsValidVersion(version) ? version : null;
            }
        }

        /// <summary>The terms page's address, or null.</summary>
        public string Address
        {
            get { return m_address; }
        }

        /// <summary>True when the account accepted the current version. False when there is no version.</summary>
        public bool HasAccepted(Guid user)
        {
            string version = Version;
            return version != null && m_store.Has(user, version);
        }

        /// <summary>Records that the account accepted the current version, the way <paramref name="via"/> says. False when it had already (nothing changed).</summary>
        /// <exception cref="InvalidOperationException">There is no version to accept.</exception>
        public bool Record(Guid user, int via)
        {
            string version = Version ?? throw new InvalidOperationException("There is no terms version to accept.");
            return m_store.Record(user, version, via);
        }

        /// <summary>Every version the account accepted, newest first.</summary>
        public IReadOnlyList<TermsAcceptance> History(Guid user)
        {
            return m_store.List(user);
        }

        /// <summary>
        /// The <c>message</c> of a <c>tos</c> answer (ADR 0051 decision 8.5). The viewer opens it as an address only when it contains <c>http://</c>, so an <c>https</c> address is given the fragment <c>#http://</c> (a fragment
        /// never reaches a server and changes nothing a browser loads); one that holds <c>http://</c> already is left as it is. The operator's own text replaces the whole message and is never changed.
        /// </summary>
        public string LoginMessage()
        {
            if (m_loginMessage != null)
                return m_loginMessage;
            if (m_address == null)
                return PlainMessage;
            return m_address.Contains("http://", StringComparison.OrdinalIgnoreCase) ? m_address : m_address + "#http://";
        }
    }
}
