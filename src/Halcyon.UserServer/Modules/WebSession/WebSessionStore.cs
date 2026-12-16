using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Security;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>The numbers and the two small functions of the sign-in token and the browser session (ADR 0051 decision 10).</summary>
    public static class WebSessionRules
    {
        /// <summary>The most sessions one account holds from one login session; the next is refused.</summary>
        public const int MaxSessionsPerAccount = 8;

        /// <summary>The longest a sign-in token may live in a store, whatever the setting says (the setting's own top is 600 s).</summary>
        public static readonly TimeSpan MaxTokenLife = TimeSpan.FromMinutes(10);

        /// <summary>The longest a sign-in step (what links the two steps of a sign-in on the pages) may live in a store, whatever <see cref="SignInStepLife"/> says.</summary>
        public static readonly TimeSpan MaxStepLife = TimeSpan.FromMinutes(30);

        /// <summary>How long the step between a right password and the second factor lives: the time to find a phone and read a code.</summary>
        public static readonly TimeSpan SignInStepLife = TimeSpan.FromMinutes(5);

        /// <summary>How many wrong codes one step chain takes (each wrong code hands out a new step with one try fewer): the second factor's own limits bind as well.</summary>
        public const int SignInStepTries = 3;

        /// <summary>The login session of a browser session that was made by the sign-in page: none (it is bound to no login session, ADR 0051 decision 10, the note of 2026-12-15).</summary>
        public static readonly Guid PageLogin = Guid.Empty;

        /// <summary>The longest a browser session may live in a store (the setting's own top is 168 hours).</summary>
        public static readonly TimeSpan MaxSessionLife = TimeSpan.FromHours(168);

        /// <summary>Characters of a token or session value: 32 random bytes in base64url, no padding.</summary>
        public const int ValueLength = 43;

        /// <summary>A new token or session value: 32 bytes from the system's random source, in base64url (43 characters).</summary>
        public static string NewValue()
        {
            return Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        /// <summary>What a store keeps in place of a value: the SHA-256 of its UTF-8 text, 64 lower-case hex digits.</summary>
        public static string Hash(string value)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
        }

        /// <summary>
        /// A short fingerprint of the account's password as stored: the first 16 hex digits of the SHA-256 of the three columns a password change always rewrites (<c>passwordHash</c>, <c>passwordSalt</c> and
        /// <c>passwordMarker</c>; the toolkit writes the first two, <c>ResetUserPassword</c>, the admin API and the account page all three, and a block or a delete rewrites them too). The Argon2id text is left out on
        /// purpose: the login improves it (a new cost) without any change of password, and a session must survive that. A session record keeps this and not the hash, and the check compares it with the stored row (review M2 of item C4).
        /// </summary>
        public static string AccountFingerprint(UserProfileData profile)
        {
            if (profile == null)
                throw new ArgumentNullException(nameof(profile));
            string text = (profile.PasswordHash ?? String.Empty) + "\0" + (profile.PasswordSalt ?? String.Empty) + "\0" + (profile.PasswordMarker ?? String.Empty);
            return Hash(text).Substring(0, 16);
        }

        /// <summary>Whether the account cannot log in: blocked by either marker, or soft-deleted. A session is never made for it and one it had is over.</summary>
        public static bool IsBlockedOrDeleted(UserProfileData profile)
        {
            return PasswordVerifier.IsBlocked(profile) || AccountRules.IsDeletedEmail(profile.ID.Guid, profile.Email);
        }

        /// <summary>Whether a text has the shape of a value this service makes. A text that has not is never looked up.</summary>
        public static bool LooksLikeValue(string text)
        {
            if (text == null || text.Length != ValueLength)
                return false;
            foreach (char c in text)
            {
                bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
                if (!ok)
                    return false;
            }
            return true;
        }

        /// <summary>Whether a text is a hash this service makes: 64 lower-case hex digits.</summary>
        public static bool LooksLikeHash(string text)
        {
            if (text == null || text.Length != 64)
                return false;
            foreach (char c in text)
            {
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                    return false;
            }
            return true;
        }

        internal static void CheckLife(TimeSpan life, TimeSpan max, string name)
        {
            if (life <= TimeSpan.Zero || life > max)
                throw new ArgumentOutOfRangeException(name, "A lifetime is more than nothing and at most " + max + ".");
        }
    }

    /// <summary>How a browser session was made: by the viewer's sign-in token (bound to the login session it was issued to) or by the sign-in page of the grid pages (bound to none).</summary>
    public enum WebSessionKind
    {
        /// <summary>By the viewer's token (<c>POST /session</c>): ends with the login session, as ADR 0051 decision 10.5 says.</summary>
        Token,

        /// <summary>By the sign-in page: ends at <c>max_hours</c>, on sign-out, on a change of the password, on the operator's block, delete, password set or two-factor reset, and when the switch is turned off.</summary>
        Page,
    }

    /// <summary>
    /// What a sign-in step holds: the account whose password has passed, how many wrong codes the step chain may still take, and the <b>binding</b> to the browser that was given it (the SHA-256, in hex, of that browser's form cookie as the
    /// pages work it out; review L3 of item C6): a step posted from a browser with another binding is no step. The binding is not a secret of the account and holds neither the cookie nor a password.
    /// </summary>
    public readonly struct SignInStep
    {
        public SignInStep(Guid account, int tries, string binding)
        {
            Account = account;
            Tries = tries;
            Binding = binding ?? String.Empty;
        }

        public Guid Account { get; }

        public int Tries { get; }

        public string Binding { get; }
    }

    /// <summary>How taking a sign-in token ended: it was <see cref="Taken"/> (this call has it, once), it was <see cref="Replayed"/> (it was taken before: the session that made is ended), or it is <see cref="Unknown"/> (never issued, expired, or already replayed).</summary>
    public enum SignInTakeOutcome
    {
        Taken,
        Replayed,
        Unknown,
    }

    /// <summary>The answer of taking a token: the account and the login session it was issued to, when <see cref="Outcome"/> is <see cref="SignInTakeOutcome.Taken"/>.</summary>
    public readonly struct SignInTake
    {
        public SignInTake(SignInTakeOutcome outcome, Guid account, Guid loginSession)
        {
            Outcome = outcome;
            Account = account;
            LoginSession = loginSession;
        }

        public SignInTakeOutcome Outcome { get; }

        public Guid Account { get; }

        public Guid LoginSession { get; }
    }

    /// <summary>
    /// What a store keeps of a browser session: the account, the login session it was signed in from, the anti-forgery value the pages put in their forms, when it was made (Unix seconds), a fingerprint of the account's password at that time and the generation the sessions were at (see <see cref="IWebSessionStore.ReadGeneration"/>). Nothing of the session's own value.
    /// </summary>
    public sealed class WebSessionRecord
    {
        public WebSessionRecord(Guid account, Guid loginSession, string antiForgery, long created, string fingerprint, long generation = 0, WebSessionKind kind = WebSessionKind.Token, long pageGeneration = 0)
        {
            Generation = generation;
            Kind = kind;
            PageGeneration = pageGeneration;
            Account = account;
            LoginSession = loginSession;
            AntiForgery = antiForgery ?? throw new ArgumentNullException(nameof(antiForgery));
            Created = created;
            Fingerprint = fingerprint ?? throw new ArgumentNullException(nameof(fingerprint));
        }

        public Guid Account { get; }

        /// <summary>The login session a <see cref="WebSessionKind.Token"/> session was signed in from; <see cref="WebSessionRules.PageLogin"/> (the nil id) for a <see cref="WebSessionKind.Page"/> session.</summary>
        public Guid LoginSession { get; }

        /// <summary>How the session was made.</summary>
        public WebSessionKind Kind { get; }

        /// <summary>The generation of the page-made sessions the store was at when this one was made (<see cref="IWebSessionStore.ReadPageGeneration"/>); 0 for a token session, which never reads it.</summary>
        public long PageGeneration { get; }

        public string AntiForgery { get; }

        public long Created { get; }

        /// <summary>What the account's password was when the session was made (<see cref="WebSessionRules.AccountFingerprint"/>): the session is over when the stored row no longer gives this.</summary>
        public string Fingerprint { get; }

        /// <summary>The generation of the sessions the store was at when this one was made (<see cref="IWebSessionStore.ReadGeneration"/>): a session of an earlier generation is no session.</summary>
        public long Generation { get; }

        internal string ToJson()
        {
            // A record of the viewer's token is exactly what it was; a page-made one adds its kind and its generation.
            if (Kind == WebSessionKind.Page)
                return JsonSerializer.Serialize(new { a = Account.ToString("D"), l = LoginSession.ToString("D"), f = AntiForgery, c = Created, p = Fingerprint, g = Generation, k = "p", q = PageGeneration });
            return JsonSerializer.Serialize(new { a = Account.ToString("D"), l = LoginSession.ToString("D"), f = AntiForgery, c = Created, p = Fingerprint, g = Generation });
        }

        /// <summary>The record in a text, or null when the text is not one this service wrote. Never throws and never quotes the text.</summary>
        internal static WebSessionRecord FromJson(string text)
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(text);
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !Guid.TryParseExact(root.GetProperty("a").GetString(), "D", out Guid account)
                    || !Guid.TryParseExact(root.GetProperty("l").GetString(), "D", out Guid login)
                    || root.GetProperty("f").GetString() is not string forgery
                    || !root.GetProperty("c").TryGetInt64(out long created)
                    || root.GetProperty("p").GetString() is not string fingerprint
                    || !root.GetProperty("g").TryGetInt64(out long generation))
                    return null;
                WebSessionKind kind = WebSessionKind.Token;
                long pageGeneration = 0;
                if (root.TryGetProperty("k", out JsonElement k))
                {
                    if (k.ValueKind != JsonValueKind.String || k.GetString() != "p" || !root.TryGetProperty("q", out JsonElement q) || !q.TryGetInt64(out pageGeneration))
                        return null;
                    kind = WebSessionKind.Page;
                }
                if ((kind == WebSessionKind.Page) != (login == WebSessionRules.PageLogin))
                    return null;
                return new WebSessionRecord(account, login, forgery, created, fingerprint, generation, kind, pageGeneration);
            }
            catch (Exception e) when (e is JsonException || e is KeyNotFoundException || e is InvalidOperationException || e is FormatException || e is ArgumentException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// The sign-in tokens and the browser sessions, kept by the hash of their values (ADR 0051 decisions 10 and 17): in this process's memory when the grid runs one copy and has no shared store
    /// (<see cref="MemoryWebSessionStore"/>), and in the grid's shared store otherwise (<see cref="RespWebSessionStore"/>). A store never sees a token's or a session's own value. Methods of a shared store throw
    /// <see cref="Halcyon.SharedStore.SharedStoreUnavailableException"/> when the store cannot be reached; the service turns that into a refusal, never into a session.
    /// </summary>
    public interface IWebSessionStore
    {
        /// <summary>Keeps a token (by its hash) for <paramref name="life"/>, with the account and the login session it was issued to.</summary>
        /// <exception cref="ArgumentOutOfRangeException">The lifetime is not more than nothing and at most <see cref="WebSessionRules.MaxTokenLife"/>.</exception>
        void PutSignIn(string tokenHash, Guid account, Guid loginSession, TimeSpan life);

        /// <summary>
        /// Takes the token: read and deleted in one step, so that two callers cannot both have it, and marked as used by <paramref name="sessionHash"/> for <paramref name="markLife"/>. A token that was taken already (its mark
        /// is there) is a replay: the mark is deleted, the session it names is ended and the answer is <see cref="SignInTakeOutcome.Replayed"/>. A token that was never issued leaves nothing behind.
        /// </summary>
        SignInTake TakeSignIn(string tokenHash, string sessionHash, TimeSpan markLife);

        /// <summary>
        /// Makes the session of a token that was taken, when the mark the take left is still this session's (a second exchange that came between has taken it and ended nothing yet: then this session is not made). The account's
        /// sessions of other login sessions end, and an account holds at most <see cref="WebSessionRules.MaxSessionsPerAccount"/> from one login session; false when nothing was made.
        /// </summary>
        bool OpenSession(string tokenHash, string sessionHash, WebSessionRecord record, TimeSpan life);

        /// <summary>
        /// Makes the session of a sign-in on the pages (<see cref="WebSessionKind.Page"/>, no token and no login session): nothing is ended by it but the account's oldest page session when it already holds
        /// <see cref="WebSessionRules.MaxSessionsPerAccount"/> of them. A session of the viewer's token is never touched by it, and a page session is never touched by a token's exchange.
        /// </summary>
        /// <exception cref="ArgumentException">The record is not of kind <see cref="WebSessionKind.Page"/>.</exception>
        void OpenPageSession(string sessionHash, WebSessionRecord record, TimeSpan life);

        /// <summary>Keeps a sign-in step (by its hash) for <paramref name="life"/>: the account whose password has passed, the tries left and the browser binding (<see cref="SignInStep.Binding"/>).</summary>
        void PutSignInStep(string stepHash, Guid account, int tries, string binding, TimeSpan life);

        /// <summary>Takes the step: read and deleted in one step, so two callers cannot both have it. Null for one that was never made, has lapsed or was taken.</summary>
        SignInStep? TakeSignInStep(string stepHash);

        /// <summary>The generation of the page-made sessions (0 until a user server that starts with the sign-in page off has raised it); a shared store throws <see cref="Halcyon.SharedStore.SharedStoreUnavailableException"/> when it cannot be read.</summary>
        long ReadPageGeneration();

        /// <summary>The session with that hash, or null when there is none, it ended, or what is stored is not a session this service wrote.</summary>
        WebSessionRecord FindSession(string sessionHash);

        /// <summary>Ends one session; false when there was none.</summary>
        bool EndSession(string sessionHash);

        /// <summary>Ends the account's sessions made from one login session (those of the viewer's token: a page-made session has none) and says how many ended.</summary>
        int EndLoginSession(Guid account, Guid loginSession);

        /// <summary>Ends every session of the account and says how many ended.</summary>
        int EndAccount(Guid account);

        /// <summary>Ends every session of the account but the one with this hash (the browser that is making the change) and says how many ended.</summary>
        int EndAccountExcept(Guid account, string keepSessionHash);

        /// <summary>The generation the sessions are made under (0 until a user server that starts with the browser session off has raised it); a shared store throws <see cref="Halcyon.SharedStore.SharedStoreUnavailableException"/> when it cannot be read.</summary>
        long ReadGeneration();
    }
}
