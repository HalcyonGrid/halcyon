using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.GridPages
{
    /// <summary>
    /// What <c>password-reset/redeem</c> answered a reset: a word from the contract's list (<see cref="AccountServiceClient.RedeemOutcomes"/>), <c>closed</c> for a user server that has no such route (the feature is off:
    /// the <c>404</c>), or <c>unavailable</c> for any other way of getting no usable answer (not reachable, a timeout, a status or a word that is not the contract's).
    /// </summary>
    internal sealed record PasswordResetAnswer(string Outcome)
    {
        public static readonly PasswordResetAnswer Closed = new PasswordResetAnswer("closed");

        public static readonly PasswordResetAnswer Unavailable = new PasswordResetAnswer("unavailable");
    }

    /// <summary>
    /// The calls of the password reset page (ADR 0051 decision 9, brief 123 item C3 stage 2). Stage 1 made no options route, so the page learns whether the feature is on from <c>password-reset/redeem</c> itself:
    /// the user server registers the route only while <c>[PasswordReset] channels</c> is not empty, so a <c>404</c> is "off". A question is a call with a body that has no fields, which a user server that has the route
    /// answers with <c>400 bad_request</c> before it reads an account, a counter or a code, and does not count.
    /// </summary>
    internal sealed partial class AccountServiceClient
    {
        public const string RedeemPath = "/account-service/v1/password-reset/redeem";

        /// <summary>The words a redeem may be answered with; any other word is no answer.</summary>
        public static readonly string[] RedeemOutcomes = { "ok", "refused", "bad_new_password", "busy" };

        /// <summary>True when the feature is on: the user server has the route. False for a <c>404</c> and for any failure to ask (the page is then the closed page, as sign-up's is). Nothing about a visitor is sent.</summary>
        public async Task<bool> PasswordResetIsOnAsync(CancellationToken cancel)
        {
            if (!Configured)
                return false;

            (byte[] body, string failure) = await CallAsync(RedeemPath, "{}", cancel).ConfigureAwait(false);
            if (body == null && failure == "status 400")
                return true;
            if (body == null && failure == "status 404")
                return false;

            // Anything else (a 200 for a call with no fields, a 401, a 500, a timeout) is not the answer of a user server that has the route: closed, and the log says which class it was.
            Report(failure ?? "answer not understood", "password reset shows as closed");
            return false;
        }

        /// <summary>
        /// Redeems the code an operator gave the resident (<c>password-reset/redeem</c>). The name, the code and the new password are the visitor's and <paramref name="address"/> the browser's; none is logged. A <c>POST</c>
        /// that set a password is never retried.
        /// </summary>
        public async Task<PasswordResetAnswer> RedeemPasswordResetAsync(string address, string first, string last, string code, string newPassword, CancellationToken cancel)
        {
            if (!Configured)
                return PasswordResetAnswer.Closed;

            string json = JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["address"] = address ?? String.Empty,
                ["first"] = first ?? String.Empty,
                ["last"] = last ?? String.Empty,
                ["code"] = code ?? String.Empty,
                ["new_password"] = newPassword ?? String.Empty,
            });
            (byte[] body, string failure) = await CallAsync(RedeemPath, json, cancel).ConfigureAwait(false);
            if (body == null && failure == "status 404")
                return PasswordResetAnswer.Closed;
            if (body != null)
            {
                if (TryParseRedeem(body, out PasswordResetAnswer answer))
                    return answer;
                failure = "answer not understood";
            }

            // unavailable, error, bad_request and every status but 200 are the one answer "not available": the cause is not said to a visitor, only to the log.
            Report(failure ?? "no answer", "password reset says it is not available");
            return PasswordResetAnswer.Unavailable;
        }

        private static bool TryParseRedeem(byte[] body, out PasswordResetAnswer answer)
        {
            answer = null;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 8 }))
                {
                    JsonElement root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("outcome", out JsonElement outcome) || outcome.ValueKind != JsonValueKind.String)
                        return false;

                    string word = outcome.GetString();
                    if (Array.IndexOf(RedeemOutcomes, word) < 0)
                        return false;

                    answer = new PasswordResetAnswer(word);
                    return true;
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }
    }
}
