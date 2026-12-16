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
}
