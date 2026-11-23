using System;
using System.Collections.Generic;

namespace Halcyon.WireCompare.Compare
{
    /// <summary>A request the viewer or the region sends and the message that answers it.</summary>
    internal sealed class ResponsePair
    {
        public ResponsePair(string request, bool requestOut, string response)
        {
            Request = request;
            RequestOut = requestOut;
            Response = response;
        }

        public string Request { get; }

        /// <summary>True when the viewer sends the request (<c>out</c>) and the region answers; false when the region asks and the viewer answers.</summary>
        public bool RequestOut { get; }

        public string Response { get; }

        public string Label => Request + " -> " + Response;
    }

    internal static class ResponsePairs
    {
        public static IReadOnlyList<ResponsePair> All { get; } = Array.Empty<ResponsePair>();
    }
}
