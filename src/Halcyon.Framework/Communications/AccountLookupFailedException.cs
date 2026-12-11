using System;

namespace Halcyon.Framework.Communications
{
    /// <summary>
    /// An account could not be looked up: the database (or the user server in front of it) did not answer. It is not "there is no such account", and a caller that is about to refuse, create, forget or count a failure
    /// on the strength of a missing account must not take it for one (handoff brief 123 item L3). The message names the kind of failure and never a statement, a name or a credential.
    /// </summary>
    public sealed class AccountLookupFailedException : Exception
    {
        public AccountLookupFailedException() : base("the account could not be looked up just now")
        {
        }

        public AccountLookupFailedException(Exception inner) : base("the account could not be looked up just now (" + (inner?.GetType().Name ?? "no answer") + ")", inner)
        {
        }
    }
}
