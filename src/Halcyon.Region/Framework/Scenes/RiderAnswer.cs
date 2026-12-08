using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>Where a region says a rider is (ADR 0048 point 4, the rider query).</summary>
    public enum RiderWhere
    {
        /// <summary>The avatar is here: held, or a root with its viewer (a ride that was taken back leaves it a root of the region left). The region asked is the answer.</summary>
        Held,
        /// <summary>The avatar is not here: it went on, and <see cref="RiderAnswer.Handle"/> is the region that holds it, with the capability path that region registered for the viewer.</summary>
        Passed,
        /// <summary>The region holds nothing of that rider and session (and has no pointer for it).</summary>
        None,
        /// <summary>No answer: the region could not be asked, or it asked on and the question was not answered (also a depth over <see cref="Halcyon.Framework.Communications.Messages.AuthorityEpoch.MaxChainDepth"/>). Never sent as a certain fact.</summary>
        Unknown,
    }

    /// <summary>
    /// The answer to the rider query, <c>GET /agent2/&lt;agent id&gt;/&lt;region handle&gt;/rider/&lt;session id&gt;</c> (ADR 0048 point 4): one line, <c>held</c>, <c>passed &lt;region handle&gt; &lt;capability path&gt;</c>,
    /// <c>none</c> or <c>unknown</c>. What a region reads of another's answer is checked here (a handle is a number, a path is made of the characters a capability path has), so that nothing that is not one reaches a viewer.
    /// </summary>
    public sealed class RiderAnswer
    {
        private static readonly Regex PathShape = new Regex("^[A-Za-z0-9_-]{1,128}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public static readonly RiderAnswer HeldHere = new RiderAnswer(RiderWhere.Held, 0, null);
        public static readonly RiderAnswer NotHere = new RiderAnswer(RiderWhere.None, 0, null);
        public static readonly RiderAnswer NoAnswer = new RiderAnswer(RiderWhere.Unknown, 0, null);

        private RiderAnswer(RiderWhere where, ulong handle, string path)
        {
            Where = where;
            Handle = handle;
            Path = path;
        }

        public RiderWhere Where { get; }

        /// <summary>For <see cref="RiderWhere.Passed"/>: the region that holds the avatar.</summary>
        public ulong Handle { get; }

        /// <summary>For <see cref="RiderWhere.Passed"/>: the capability path that region registered for the viewer.</summary>
        public string Path { get; }

        public static RiderAnswer PassedTo(ulong handle, string path)
        {
            return new RiderAnswer(RiderWhere.Passed, handle, path);
        }

        /// <summary>The body of the answer (the route's <c>200</c>).</summary>
        public string ToBody()
        {
            switch (Where)
            {
                case RiderWhere.Held: return "held";
                case RiderWhere.Passed: return "passed " + Handle.ToString(CultureInfo.InvariantCulture) + " " + Path;
                case RiderWhere.None: return "none";
                default: return "unknown";
            }
        }

        /// <summary>What the region asked makes of the HTTP status and body of the answer: anything that is not a <c>200</c> with one of the four lines is <see cref="RiderWhere.Unknown"/> (a region of the previous minor answers <c>400</c> or a wait for a presence's <c>True</c>).</summary>
        public static RiderAnswer Read(int status, string body)
        {
            if (status != 200 || string.IsNullOrEmpty(body))
                return NoAnswer;
            string[] parts = body.Trim().Split(' ');
            if (parts.Length == 1)
            {
                if (parts[0] == "held") return HeldHere;
                if (parts[0] == "none") return NotHere;
                return NoAnswer;
            }
            if (parts.Length == 3 && parts[0] == "passed"
                && ulong.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out ulong handle) && handle != 0
                && PathShape.IsMatch(parts[2]))
                return PassedTo(handle, parts[2]);
            return NoAnswer;
        }

        public override string ToString()
        {
            return ToBody();
        }
    }
}
