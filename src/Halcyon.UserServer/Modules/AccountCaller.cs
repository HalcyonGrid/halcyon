using System;
using System.Net;
using System.Text.Json;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Services;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>The resident a call is for, as the browser session says it: the account, its profile and the session's anti-forgery value (ADR 0051 decision 11).</summary>
    public sealed class ResidentSession
    {
        public ResidentSession(Guid account, UserProfileData profile, string antiForgery)
        {
            Account = account;
            Profile = profile ?? throw new ArgumentNullException(nameof(profile));
            AntiForgery = antiForgery;
        }

        public Guid Account { get; }

        public UserProfileData Profile { get; }

        public string AntiForgery { get; }
    }

    /// <summary>
    /// Who a resident call of the account service is for, and that the password was asked again (ADR 0051 decision 11, brief 123 item C4 stage 3; review M2 of item C1). The calls of <c>account/invites</c>,
    /// <c>account/terms</c> and <c>account/password</c> carry <b>the browser session's value</b> and the resident's password, and nothing in the body names an account: <see cref="Identify"/> finds the account the
    /// session belongs to (<see cref="WebSessionService.Identify"/>), so a caller that holds only the channel's token acts as no resident, and <see cref="AskAgain"/> checks the password through the login's own gate and
    /// throttle (<see cref="LoginService.CheckAccountPassword"/>), so the account service is no new place to guess one. A password is never in an answer, a log line or an exception.
    /// </summary>
    public sealed class AccountCaller
    {
        private readonly WebSessionService m_sessions;
        private readonly Func<UserProfileData, string, IPAddress, bool> m_passwordIsRight;

        public AccountCaller(WebSessionService sessions, Func<UserProfileData, string, IPAddress, bool> passwordIsRight)
        {
            m_sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
            m_passwordIsRight = passwordIsRight ?? throw new ArgumentNullException(nameof(passwordIsRight));
        }

        /// <summary>
        /// The resident of a call: its <c>session</c>. Null when there is one (and <paramref name="resident"/> is set); otherwise the answer to give: <c>400 bad_request</c> for a call that carries no session value
        /// (absent, null or not a string) and <c>no_session</c> for a value that belongs to no one. A <c>user_id</c> or any other field naming an account is never read.
        /// </summary>
        public AccountServiceAnswer Identify(JsonElement? body, out ResidentSession resident)
        {
            resident = null;
            if (!TryText(body, "session", out string session))
                return new AccountServiceAnswer(400, "bad_request", null);

            resident = m_sessions.Identify(session);
            return resident == null ? new AccountServiceAnswer(200, "no_session", null) : null;
        }

        /// <summary>
        /// Asks the resident's password again: the call's <c>password</c> and <c>address</c> (the visitor's, as the pages work it out; one that is missing or is no address is counted as no address at all, which is no way
        /// past a limit). Null when the password is right; <c>400 bad_request</c> when the call carries none, and <c>bad_password</c> for a wrong one, an empty one (which costs no check), or a try the throttle or the gate refuses.
        /// </summary>
        public AccountServiceAnswer AskAgain(JsonElement? body, ResidentSession resident)
        {
            if (resident == null)
                throw new ArgumentNullException(nameof(resident));
            if (!TryText(body, "password", out string password))
                return new AccountServiceAnswer(400, "bad_request", null);
            if (password.Length == 0)
                return new AccountServiceAnswer(200, "bad_password", null);

            IPAddress address = IPAddress.None;
            if (body.Value.TryGetProperty("address", out JsonElement text) && text.ValueKind == JsonValueKind.String && IPAddress.TryParse(text.GetString(), out IPAddress parsed))
                address = parsed;

            return m_passwordIsRight(resident.Profile, password, address) ? null : new AccountServiceAnswer(200, "bad_password", null);
        }

        /// <summary>A string property; false when the body has none, or it is null or not a string.</summary>
        private static bool TryText(JsonElement? body, string name, out string value)
        {
            value = null;
            if (body == null || body.Value.ValueKind != JsonValueKind.Object || !body.Value.TryGetProperty(name, out JsonElement element) || element.ValueKind != JsonValueKind.String)
                return false;
            value = element.GetString();
            return value != null;
        }
    }
}
