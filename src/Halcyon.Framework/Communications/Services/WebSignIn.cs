using LibreMetaverse;

namespace Halcyon.Framework.Communications.Services
{
    /// <summary>What a login answer carries to let the grid's pages sign the account in (ADR 0051 decision 10): where to send the browser and the one-use token that goes with it (<c>token=</c> and 43 characters).</summary>
    public sealed record WebSignIn(string Url, string Token);

    /// <summary>
    /// Makes the sign-in token of a successful login (ADR 0051 decision 10, brief 123 item C4 stage 1). The user server's browser session service implements it; the login method asks it once per successful login, after the
    /// login session is committed. A null answer is a login without the two fields (the switch is off, or a condition for it is not met, which the service has said once in the log); a failure is the same, never a failed login.
    /// </summary>
    public interface IWebSignInIssuer
    {
        WebSignIn Issue(UUID account, UUID loginSession);
    }
}
