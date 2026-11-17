using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using log4net;

namespace Halcyon.ImBridge.Messaging
{
    internal enum InviteOutcome
    {
        /// <summary>The server made an invite for exactly the name asked: <see cref="InviteResult.Link"/> is what the resident opens.</summary>
        Created,

        /// <summary>The server said the name is reserved (an unredeemed invite has it) or taken (an account has it): draw another.</summary>
        NameUnavailable,

        /// <summary>The server did not make an invite (down, refused, an answer that is not one, a name-less invite).</summary>
        Failed,
    }

    internal sealed record InviteResult(InviteOutcome Outcome, string Link);

    /// <summary>
    /// The one call the bridge makes to the XMPP server's HTTP API: <c>POST /api/generate_invite_with_username</c> with HTTP Basic for the dedicated account whose <c>api_permissions</c>
    /// entry lists only that command (docs/in-world-messaging.md section 7, ADR messaging/0001 Amendment 1). The name is checked before the call (an empty name makes a name-less
    /// invite on ejabberd, and a name outside the allowed set never leaves the process) and the answer after it (the invite must be for exactly that name). The answers
    /// <c>"reserved"</c> and <c>"Username already taken"</c>, JSON strings with status 200, mean "draw another name". Nothing here is logged but the type of a failure: the token is in
    /// the answer, the credential is in the request.
    /// </summary>
    internal sealed class InviteClient : IDisposable
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(InviteClient));

        // What a generated name is made of (decision 7): lower-case letters, digits and hyphens, not starting or ending with a hyphen, 64 characters at most.
        private static readonly Regex Allowed = new Regex("^[a-z0-9]([a-z0-9-]{0,62}[a-z0-9])?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private const int MaxAnswerBytes = 16 * 1024;
        private const int MaxLinkLength = 512;

        private readonly HttpClient m_http;
        private readonly string m_url;
        private readonly string m_host;
        private readonly string m_authorization;

        public InviteClient(ImBridgeSettings settings, HttpMessageHandler handler = null)
        {
            IsConfigured = !String.IsNullOrWhiteSpace(settings.XmppAdminApiUrl) && !String.IsNullOrWhiteSpace(settings.XmppAdminUser) && !String.IsNullOrEmpty(settings.XmppAdminPassword);
            m_host = settings.XmppDomain.Trim().ToLowerInvariant();
            if (IsConfigured)
            {
                m_url = settings.XmppAdminApiUrl.TrimEnd('/') + "/api/generate_invite_with_username";
                m_authorization = Convert.ToBase64String(Encoding.UTF8.GetBytes(settings.XmppAdminUser + ":" + settings.XmppAdminPassword));
            }

            // Inside the grid: never through a proxy, never a redirect (a redirect would carry the credential somewhere else), a timeout of its own on every call.
            m_http = handler == null
                ? new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = MaxAnswerBytes }
                : new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = MaxAnswerBytes };
        }

        /// <summary>Whether the invite API is set up (<c>xmpp_admin_api_url</c>, user and password).</summary>
        public bool IsConfigured { get; }

        /// <summary>True for a name the bridge will send: what decision 7's generator makes and nothing else.</summary>
        public static bool IsAllowedName(string account)
        {
            return !String.IsNullOrEmpty(account) && Allowed.IsMatch(account);
        }

        /// <summary>Asks for an invite for <paramref name="account"/>. Never throws for a failure of the call or the answer.</summary>
        public async Task<InviteResult> CreateAsync(string account, CancellationToken cancellationToken)
        {
            if (!IsConfigured || !IsAllowedName(account))
                return new InviteResult(InviteOutcome.Failed, null);

            try
            {
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, m_url))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Basic", m_authorization);
                    request.Content = new StringContent(JsonSerializer.Serialize(new { username = account, host = m_host }), Encoding.UTF8, "application/json");
                    using (HttpResponseMessage response = await m_http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                    {
                        if (response.StatusCode != System.Net.HttpStatusCode.OK)
                        {
                            Log.Warn("[IM BRIDGE] The XMPP server's invite API refused a request (status " + (int)response.StatusCode + ").");
                            return new InviteResult(InviteOutcome.Failed, null);
                        }

                        string text = await ReadBoundedAsync(response, cancellationToken).ConfigureAwait(false);
                        return text == null ? new InviteResult(InviteOutcome.Failed, null) : Interpret(text, account);
                    }
                }
            }
            catch (Exception e) when (e is HttpRequestException || e is IOException || e is TaskCanceledException || e is InvalidOperationException || e is JsonException)
            {
                if (cancellationToken.IsCancellationRequested)
                    throw;
                Log.Warn("[IM BRIDGE] The XMPP server's invite API did not answer (" + e.GetType().Name + ").");
                return new InviteResult(InviteOutcome.Failed, null);
            }
        }

        private static async Task<string> ReadBoundedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            using (Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            using (MemoryStream buffer = new MemoryStream())
            {
                byte[] chunk = new byte[4096];
                int read;
                while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    if (buffer.Length + read > MaxAnswerBytes)
                    {
                        Log.Warn("[IM BRIDGE] The XMPP server's invite API answered with more than a reply to one invite can be.");
                        return null;
                    }

                    buffer.Write(chunk, 0, read);
                }

                return Encoding.UTF8.GetString(buffer.ToArray());
            }
        }

        private static InviteResult Interpret(string text, string account)
        {
            using (JsonDocument json = JsonDocument.Parse(text))
            {
                JsonElement root = json.RootElement;
                if (root.ValueKind == JsonValueKind.String)
                {
                    string word = root.GetString();
                    if (String.Equals(word, "reserved", StringComparison.Ordinal) || String.Equals(word, "Username already taken", StringComparison.Ordinal))
                        return new InviteResult(InviteOutcome.NameUnavailable, null);
                    return new InviteResult(InviteOutcome.Failed, null);
                }

                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("invite_uri", out JsonElement uriElement) || uriElement.ValueKind != JsonValueKind.String)
                    return new InviteResult(InviteOutcome.Failed, null);

                // The invite must be for the name asked, and for no other: a name-less invite (an empty username) is `xmpp:<host>?register;...`, one for another name is another's.
                string uri = uriElement.GetString();
                if (uri == null || !uri.StartsWith("xmpp:" + account + "@", StringComparison.OrdinalIgnoreCase) || uri.Length > MaxLinkLength || uri.Any(char.IsWhiteSpace))
                    return new InviteResult(InviteOutcome.Failed, null);

                string link = uri;
                if (root.TryGetProperty("landing_page", out JsonElement landing) && landing.ValueKind == JsonValueKind.String)
                {
                    string page = landing.GetString();
                    if (page != null && page.Length <= MaxLinkLength && !page.Any(char.IsWhiteSpace) && Uri.TryCreate(page, UriKind.Absolute, out Uri parsed)
                        && (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps))
                        link = page;
                }

                return new InviteResult(InviteOutcome.Created, link);
            }
        }

        public void Dispose()
        {
            m_http.Dispose();
        }
    }
}
