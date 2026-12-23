using System;
using System.Net;
using System.Reflection;
using log4net;

namespace Halcyon.Framework.Communications.Services
{
    /// <summary>How a website's password check came out (<see cref="CredentialCheck.Check"/>).</summary>
    public enum CredentialResult
    {
        /// <summary>The password is the account's, within every limit, the account may log in, and its second factor (if it has one) was given and is right.</summary>
        Good,

        /// <summary>The password is right and the account has a confirmed second factor, and the code is missing or wrong.</summary>
        SecondFactor,

        /// <summary>Every other outcome about the account, and the two answers that are fast on purpose: one answer for all.</summary>
        Refused,

        /// <summary>The account, or its second factor, could not be read. Nothing about the account is said.</summary>
        Unavailable,
    }

    /// <summary>
    /// A website's request: what the visitor typed as the name (read as the viewer's login reads it), the password, a code of the second factor if the visitor gave one, and the visitor's address as the website saw it
    /// (never null; the route has refused an address no visitor has).
    /// </summary>
    public sealed record CredentialRequest(string Name, string Password, string Code, IPAddress Address);

    /// <summary>
    /// The answer. <paramref name="Account"/> is the account the name resolved to, whatever the result (null when it resolved to none, or when it could not be looked up): for the audit line only, an answer never carries it but for
    /// <see cref="CredentialResult.Good"/>. <paramref name="FirstName"/> and <paramref name="LastName"/> are as stored and only for <see cref="CredentialResult.Good"/>; <paramref name="RecoveryCode"/> says the second factor was a recovery code, which is spent.
    /// </summary>
    public sealed record CredentialAnswer(CredentialResult Result, Guid? Account = null, string FirstName = null, string LastName = null, bool RecoveryCode = false);

    /// <summary>
    /// The password check of a website's account jobs (<c>POST /v1/users/credentials:check</c>, ADR 0052 point 4): the sign-in page's check (<see cref="LoginService.CheckSignIn"/>, which is one function for both), then the code of the second
    /// factor by <see cref="AccountTwoFactor.Verify"/> when the account has one. <b>It is not a login</b>: no last login, no <c>LoginHistory</c> row, no token, no session and no terms; and a remembered computer is neither honoured nor made.
    /// <list type="bullet">
    /// <item><b>The viewer login's counters are read, never written</b>: <see cref="LoginService.Throttle"/> (by account and by address) refuses a name and address, or an address, that is over the viewer login's limit, as a viewer login would, and
    /// <see cref="LoginService.Gate"/> is the same, with the gate's slot taken under the visitor's address. The check counts its own tries and failures in <see cref="LoginService.PasswordCheckThrottle"/> (the same limits, a purpose of its own), and a ceiling of wrong passwords per
    /// account from every address in an hour; a right password forgets only its own pair, and never lowers the ceiling. The second factor's counters and lock are the viewer login's. A wrong password is counted and its answer is not held back by the name's slowing.</item>
    /// <item><b>One refusal.</b> Every reason is <see cref="CredentialResult.Refused"/> after the time of one password check (an unknown name spends it, a refusal also the read of a row). Two things are fast on purpose and say nothing about an account: a field past
    /// its bound, or a name the rule reads as no name; a full gate is fast too, as in the sign-in page.</item>
    /// <item><b>A code is checked only after a right password</b>, so it is never spent on a check that would fail. A missing (or empty) code is no guess and counts nothing; a wrong one counts against the second factor's limits.</item>
    /// <item>Nothing the visitor typed is logged. A recovery code that was spent is logged by the account's id, as a sign-in on the pages logs it.</item>
    /// </list>
    /// </summary>
    public sealed class CredentialCheck
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The longest first or last name looked at: the user server's own bound of a name part (a part past it is no name of anyone).</summary>
        public const int NamePartBound = 64;

        /// <summary>The longest password looked at: the sign-in page's bound. A password past it is refused at once.</summary>
        public const int PasswordBound = 256;

        /// <summary>The longest code or recovery code looked at: a recovery code is 16 characters, a code 6, and spaces and dashes are forgiven.</summary>
        public const int CodeBound = 64;

        private readonly LoginService m_login;
        private readonly UserProfileManager m_users;

        /// <param name="login">The process's login service: its throttle, gate, second factor and the grid's login level.</param>
        /// <param name="users">The user layer the account is read from again.</param>
        public CredentialCheck(LoginService login, UserProfileManager users)
        {
            m_login = login ?? throw new ArgumentNullException(nameof(login));
            m_users = users ?? throw new ArgumentNullException(nameof(users));
        }

        /// <summary>Whether the check is on: only while the viewer login's throttle is (<c>[Security] throttle_viewer_logins</c>), whose counters it reads and beside which it counts its own. With none, the check would be unlimited, so it is off, as the sign-in page is.</summary>
        public bool Enabled
        {
            get { return m_login.PasswordCheckThrottle != null; }
        }

        public CredentialAnswer Check(CredentialRequest request)
        {
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            if (request.Address == null)
                throw new ArgumentException("The visitor's address is required.", nameof(request));

            // Fast on purpose, and about no account: a field no visitor typed, or a name that is no name. Nothing is counted or looked up, and no hash is made for it.
            if (request.Name == null || request.Password == null
                || !AccountRules.TryReadTypedName(request.Name, out string first, out string last)
                || first.Length > NamePartBound || last.Length > NamePartBound
                || request.Password.Length > PasswordBound
                || (request.Code != null && request.Code.Length > CodeBound))
                return new CredentialAnswer(CredentialResult.Refused);

            SignInCheck check = m_login.CheckSignIn(m_users, first, last, request.Password, request.Address, SignInCounters.OwnBesideViewer);
            Guid? account = check.Account?.ID.Guid;
            switch (check.Outcome)
            {
                case SignInCheckOutcome.Passed:
                    return Good(check.Account, recoveryCode: false);
                case SignInCheckOutcome.SecondFactorRequired:
                    return SecondFactor(check.Account, request);
                case SignInCheckOutcome.Unavailable:
                    return new CredentialAnswer(CredentialResult.Unavailable, account);
                default:
                    return new CredentialAnswer(CredentialResult.Refused, account);
            }
        }

        private CredentialAnswer SecondFactor(UserProfileData account, CredentialRequest request)
        {
            Guid id = account.ID.Guid;

            // No code is no guess: nothing is counted, so asking cannot lock anyone out.
            if (String.IsNullOrEmpty(request.Code))
                return new CredentialAnswer(CredentialResult.SecondFactor, id);

            AccountTwoFactor factor = m_login.TwoFactor;
            if (factor == null)
                return new CredentialAnswer(CredentialResult.Unavailable, id);

            CodeCheck verdict;
            try
            {
                verdict = factor.Verify(id, request.Code, request.Address);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // A database that fails is never read as "no second factor". The type of the failure only: a message may quote a statement.
                m_log.ErrorFormat("[LOGIN END]: The second factor of account {0} could not be checked on a password check ({1}); the check is not answered.", id, e.GetType().Name);
                return new CredentialAnswer(CredentialResult.Unavailable, id);
            }

            switch (verdict.Outcome)
            {
                case CodeOutcome.Accepted:
                    return Good(account, recoveryCode: false);
                case CodeOutcome.AcceptedRecovery:
                    // Said in the log as the viewer login says it, by id: a recovery code is spent, and the resident should make new ones.
                    m_log.InfoFormat("[LOGIN END]: Account {0} checked a password with a recovery code, which is spent.", id);
                    return Good(account, recoveryCode: true);
                case CodeOutcome.Wrong:
                    return new CredentialAnswer(CredentialResult.SecondFactor, id);
                case CodeOutcome.Locked:
                case CodeOutcome.AddressRefused:
                    m_log.WarnFormat("[LOGIN END]: Refusing the second factor of account {0} on a password check: too many wrong codes.", id);
                    return new CredentialAnswer(CredentialResult.Refused, id);
                case CodeOutcome.Unreadable:
                    m_log.ErrorFormat("[LOGIN END]: The second factor of account {0} could not be opened on a password check; the check is not answered.", id);
                    return new CredentialAnswer(CredentialResult.Unavailable, id);
                default:
                    // NotOn (turned off between two reads: nothing is let in on a guess that it stays so) and the counters that cannot be read (the answer cannot be limited): refused, as the password's own counters are.
                    m_log.WarnFormat("[LOGIN END]: The second factor of account {0} could not be limited or was turned off on a password check ({1}); the check is refused.", id, verdict.Outcome);
                    return new CredentialAnswer(CredentialResult.Refused, id);
            }
        }

        private static CredentialAnswer Good(UserProfileData account, bool recoveryCode)
        {
            return new CredentialAnswer(CredentialResult.Good, account.ID.Guid, account.FirstName, account.SurName, recoveryCode);
        }
    }
}
