using System;

namespace Halcyon.ServiceHost
{
    /// <summary>The region token: one secret per service, sent as <c>Authorization: Bearer</c>.</summary>
    public static class TokenGuard
    {
        public static byte[] Digest(string value)
        {
            throw new NotImplementedException();
        }

        public static bool Matches(string expected, string authorizationHeader)
        {
            throw new NotImplementedException();
        }
    }
}
