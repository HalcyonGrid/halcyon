using System;
using System.Text;

namespace Halcyon.ServiceHost
{
    /// <summary>
    /// The answers the host itself gives, as fixed bytes: a refused token, a failure of the service, a request the host could not read.
    /// They name no path, no setting and no cause, and they are the same bytes every time, so a caller learns nothing from them that it
    /// did not send.
    /// </summary>
    public static class ServiceResponses
    {
        public const string ContentType = "application/json";

        /// <summary>401: no token, a wrong token, another scheme, or the header twice. One body for all of them.</summary>
        public static readonly byte[] Unauthorized = Encoding.ASCII.GetBytes("{\"error\":\"unauthorized\"}");

        /// <summary>500: the service failed. Its cause is in the log (the exception's type, never its text).</summary>
        public static readonly byte[] InternalError = Encoding.ASCII.GetBytes("{\"error\":\"internal_error\"}");

        /// <summary>The body for a status the host answers itself with (400 and 413 from the web server, for a request it refused to read).</summary>
        public static byte[] ForStatus(int status)
        {
            switch (status)
            {
                case 400: return Encoding.ASCII.GetBytes("{\"error\":\"bad_request\"}");
                case 413: return Encoding.ASCII.GetBytes("{\"error\":\"too_large\"}");
                default: return Encoding.ASCII.GetBytes("{\"error\":\"error\"}");
            }
        }
    }
}
