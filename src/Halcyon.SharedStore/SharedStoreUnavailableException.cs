using System;

namespace Halcyon.SharedStore
{
    /// <summary>
    /// The shared store cannot be reached or answered with something the plumbing cannot use. Every operation the plumbing
    /// wraps throws this and nothing else (ADR 0034 point 5), whatever the client library threw. The message is fixed: it never
    /// carries the connection, a key or a value, and the library's own exception is not attached, because its text can name keys.
    /// </summary>
    public sealed class SharedStoreUnavailableException : Exception
    {
        public SharedStoreUnavailableException()
            : base("The shared store cannot be reached.")
        {
        }
    }
}
