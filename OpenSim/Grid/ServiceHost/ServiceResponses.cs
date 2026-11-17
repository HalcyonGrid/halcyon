using System;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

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

        /// <summary>
        /// Writes the host's <c>401</c>: the status, the <c>WWW-Authenticate: Bearer</c> challenge, the content type, the length and <see cref="Unauthorized"/>, exactly
        /// as the token guard does (a <c>HEAD</c> gets no body). A self-authenticated route (<see cref="TokenExemptionMode.SelfAuthenticated"/>) refuses a missing or wrong
        /// credential with this, so that a stranger cannot tell its refusal from the host's.
        /// </summary>
        public static Task WriteUnauthorizedAsync(HttpContext context)
        {
            context.Response.Clear();
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = "Bearer";
            context.Response.ContentType = ContentType;
            context.Response.ContentLength = Unauthorized.Length;
            return HttpMethods.IsHead(context.Request.Method) ? Task.CompletedTask : context.Response.Body.WriteAsync(Unauthorized).AsTask();
        }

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
