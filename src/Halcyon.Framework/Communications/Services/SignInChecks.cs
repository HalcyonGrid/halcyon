namespace Halcyon.Framework.Communications.Services
{
    /// <summary>How the password of a sign-in on the grid pages came out (<see cref="LoginService.CheckSignInPassword"/>).</summary>
    public enum SignInPasswordResult
    {
        /// <summary>The password is the account's, within the throttle's limits and the gate's room.</summary>
        Good,

        /// <summary>Every other reason there is: no such account, a wrong password, a blocked account, a try the throttle refuses, a gate that is full. The caller gives them one answer.</summary>
        Refused,

        /// <summary>The account could not be looked up (the user store did not answer). It is no wrong name or password and nothing was counted; the caller must not say "no such account".</summary>
        LookupFailed,
    }

    /// <summary>Whose counters a try of <see cref="LoginService.CheckSignIn"/> counts in.</summary>
    public enum SignInCounters
    {
        /// <summary>The viewer login's (<see cref="LoginService.Throttle"/>), shared: tries on the sign-in page and in the viewer add up, and a right password forgets the pair's failures.</summary>
        SharedWithViewer,

        /// <summary>
        /// The check's own (<see cref="LoginService.PasswordCheckThrottle"/>), beside the viewer login's: those are read, never written (a name and address, or an address, over the viewer login's limit refuses the try), the try, its failures and the
        /// ceiling per account are counted in the check's own, and a right password forgets only the check's own pair. A website's password check.
        /// </summary>
        OwnBesideViewer,
    }

    /// <summary>What a sign-in on the grid pages must do about the second factor of an account whose password has passed (<see cref="LoginService.SecondFactorForSignIn"/>).</summary>
    public enum SignInSecondFactor
    {
        /// <summary>The account has none: the password is enough.</summary>
        None,

        /// <summary>The account has a confirmed second factor: a code or a recovery code must come before a session is made.</summary>
        Required,

        /// <summary>The account's second factor cannot be looked at (a key that cannot be read, a store that does not answer, or this copy has the switch off while another copy's accounts have one): the sign-in is refused, never let in by the password alone.</summary>
        Unavailable,
    }

    /// <summary>How <see cref="LoginService.CheckSignIn"/> came out: what the password and the account's state say, before any code of a second factor is looked at.</summary>
    public enum SignInCheckOutcome
    {
        /// <summary>No: no such name, a wrong password, a blocked or deleted account, a login the grid's level refuses, a try a throttle or the gate refuses, counters that cannot be read. The caller gives them one answer.</summary>
        Refused,

        /// <summary>The account, or its second factor's state, could not be read (the user store did not answer, or this copy has the switch off over an account that has a second factor). Never "no such account", never a pass; nothing wrong was counted.</summary>
        Unavailable,

        /// <summary>The password is the account's, within every limit, the account may log in, and it has no second factor: the password is enough.</summary>
        Passed,

        /// <summary>As <see cref="Passed"/>, and the account has a confirmed second factor: a code or a recovery code must come before the sign-in counts.</summary>
        SecondFactorRequired,
    }

    /// <summary>
    /// What <see cref="LoginService.CheckSignIn"/> found. <paramref name="Account"/> is the account the name resolved to (null when none, or when the lookup failed): for a pass it is the row as storage has it now, for a refusal the row the
    /// login found, for the caller's log and audit line only (an answer never tells it).
    /// </summary>
    public sealed record SignInCheck(SignInCheckOutcome Outcome, UserProfileData Account);
}
