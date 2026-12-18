using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>The side of region A a neighbour is on (handoff brief 123 item A9).</summary>
    public enum CrossingSide { East, West, North, South }

    /// <summary>
    /// One earlier release in the crossing harness: the release tag (<c>10.0.2</c>) and the open side of region A its region is on.
    /// </summary>
    public sealed record PreviousNeighbour(string Tag, CrossingSide Side)
    {
        /// <summary>The name an artifact and a fixture of it carry: <c>10.0.2-west</c>.</summary>
        public string Label { get { return Tag + "-" + Side.ToString().ToLowerInvariant(); } }
    }

    /// <summary>
    /// What <c>HALCYON_CROSSING_PREVIOUS</c> says (handoff brief 123 item A9, docs/crossings.md "Crossings with an older neighbour"): the releases whose regions stand beside region A while the harness crosses, at most three, newest first. Region A has the build's
    /// own region B to its east; the earlier releases take the open sides in a fixed order: the first <b>west</b>, the second <b>north</b>, the third <b>south</b>. A side with no tag has no region. Unset, the setting is <see cref="DefaultTag"/>; set to nothing, it
    /// is no earlier release at all (the fixtures that need one are ignored).
    /// </summary>
    public static class CrossingPrevious
    {
        /// <summary>The setting's name.</summary>
        public const string Setting = "HALCYON_CROSSING_PREVIOUS";

        /// <summary>The release used when the setting is not set: the previous minor's latest patch.</summary>
        public const string DefaultTag = "10.0.2";

        /// <summary>How many earlier releases the harness stands beside region A: the three open sides.</summary>
        public const int MaxCount = 3;

        /// <summary>The open sides in the order the tags take them.</summary>
        public static readonly CrossingSide[] SideOrder = { CrossingSide.West, CrossingSide.North, CrossingSide.South };

        private static readonly Regex TagForm = new Regex(@"^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>The setting's value in the environment, read now.</summary>
        public static IReadOnlyList<PreviousNeighbour> FromEnvironment(Version build)
        {
            return Parse(Environment.GetEnvironmentVariable(Setting), build);
        }

        /// <summary>
        /// The neighbours a setting names. <paramref name="setting"/> null is the default (<see cref="DefaultTag"/>), empty or blank is none. Refused with an <see cref="ArgumentException"/> that says why: more than three tags, an empty entry, a tag that is not a
        /// release number (<c>10.0.2</c>: three numbers, no <c>v</c>, no suffix), a tag listed twice, and a tag that is not an earlier version than the build (<paramref name="build"/>'s first three numbers).
        /// </summary>
        public static IReadOnlyList<PreviousNeighbour> Parse(string setting, Version build)
        {
            if (build == null)
                throw new ArgumentNullException(nameof(build));

            string text = setting ?? DefaultTag;
            if (text.Trim().Length == 0)
                return Array.Empty<PreviousNeighbour>();

            string[] tags = text.Split(',').Select(t => t.Trim()).ToArray();
            if (tags.Length > MaxCount)
                throw new ArgumentException(Setting + " names " + tags.Length + " releases; at most " + MaxCount + " fit (west, north and south of region A): " + text);

            Version current = new Version(build.Major, build.Minor, Math.Max(build.Build, 0));
            List<PreviousNeighbour> neighbours = new List<PreviousNeighbour>();
            foreach (string tag in tags)
            {
                if (tag.Length == 0)
                    throw new ArgumentException(Setting + " has an empty entry: " + text);
                Match form = TagForm.Match(tag);
                if (!form.Success)
                    throw new ArgumentException(Setting + " has \"" + tag + "\", which is not a release tag (three numbers, for example 10.0.2): " + text);
                if (neighbours.Any(n => n.Tag == tag))
                    throw new ArgumentException(Setting + " names " + tag + " twice: " + text);

                Version version = new Version(int.Parse(form.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(form.Groups[2].Value, CultureInfo.InvariantCulture), int.Parse(form.Groups[3].Value, CultureInfo.InvariantCulture));
                if (version >= current)
                    throw new ArgumentException(Setting + " has " + tag + ", which is not an earlier version than this build (" + current + "): " + text);

                neighbours.Add(new PreviousNeighbour(tag, SideOrder[neighbours.Count]));
            }

            return neighbours;
        }
    }

    /// <summary>
    /// The frame the crossing harness measures in. A crossing is always "from region A towards its neighbour" or back, and everything that measures it (the analysis, the lanes, the scenarios, the guard) is written for a neighbour to the <b>east</b>: the
    /// border at x = 256, region A at 0 to 256, the neighbour at 256 to 512, travel along +x, the lanes at y = 122 and 112. A neighbour on another side is put in that frame by a reflection, so that nothing else has to change: <c>X</c> runs from region A
    /// across the border into the neighbour, <c>Y</c> runs along the border. West: X is 256 minus the global x; north: X is the global y and Y the global x; south: X is 256 minus the global y and Y the global x less the lane shift. (A reflection and not a rotation, so that the west
    /// side's lanes are A's own lanes continued). The north and south sides' lanes are columns of region A that are clear of its objects: the frame's lane 122 is A's column <see cref="LaneColumnShift"/> metres further east (x 195), 112 is x 185 and the platform's 80 is x 153.
    /// </summary>
    public sealed class CrossingFrame
    {
        /// <summary>A region's side in metres.</summary>
        public const double RegionSize = 256.0;

        /// <summary>How far east of the frame's lane number the column of region A is that a north or south crossing runs along (the frame's Y plus this is the global x): region A's west part is a hill and its middle is the stations, the columns of x 185 and 195 are flat and clear.</summary>
        public const double LaneColumnShift = 73.0;

        public CrossingSide Side { get; }

        /// <summary>The global direction the frame's +X points in (a unit vector) and the one its +Y points in.</summary>
        private readonly (double X, double Y) m_ex, m_ey;

        /// <summary>The offsets that put region A at 0 to 256 along the travel in the frame, and the lanes where they are wanted across it.</summary>
        private readonly double m_offsetX, m_offsetY;

        private CrossingFrame(CrossingSide side, (double, double) ex, (double, double) ey, double offsetX, double offsetY)
        {
            Side = side;
            m_ex = ex;
            m_ey = ey;
            m_offsetX = offsetX;
            m_offsetY = offsetY;
        }

        public static readonly CrossingFrame East = new CrossingFrame(CrossingSide.East, (1, 0), (0, 1), 0, 0);
        public static readonly CrossingFrame West = new CrossingFrame(CrossingSide.West, (-1, 0), (0, 1), RegionSize, 0);
        public static readonly CrossingFrame North = new CrossingFrame(CrossingSide.North, (0, 1), (1, 0), 0, -LaneColumnShift);
        public static readonly CrossingFrame South = new CrossingFrame(CrossingSide.South, (0, -1), (1, 0), RegionSize, -LaneColumnShift);

        public static CrossingFrame Of(CrossingSide side)
        {
            switch (side)
            {
                case CrossingSide.East: return East;
                case CrossingSide.West: return West;
                case CrossingSide.North: return North;
                default: return South;
            }
        }

        /// <summary>Where the neighbour's region is, in region steps from region A (x east, y north).</summary>
        public (int X, int Y) GridOffset
        {
            get
            {
                switch (Side)
                {
                    case CrossingSide.East: return (1, 0);
                    case CrossingSide.West: return (-1, 0);
                    case CrossingSide.North: return (0, 1);
                    default: return (0, -1);
                }
            }
        }

        /// <summary>A point in global metres counted from region A's south-west corner (x east, y north), in the frame.</summary>
        public (double X, double Y) ToFrame(double globalX, double globalY)
        {
            return (m_ex.X * globalX + m_ex.Y * globalY + m_offsetX, m_ey.X * globalX + m_ey.Y * globalY + m_offsetY);
        }

        /// <summary>A point of the frame in global metres counted from region A's south-west corner.</summary>
        public (double X, double Y) ToGlobal(double frameX, double frameY)
        {
            double a = frameX - m_offsetX, b = frameY - m_offsetY;
            return (a * m_ex.X + b * m_ey.X, a * m_ex.Y + b * m_ey.Y);
        }

        /// <summary>A velocity (or any direction) in the frame.</summary>
        public (double X, double Y) VelocityToFrame(double vx, double vy)
        {
            return (m_ex.X * vx + m_ex.Y * vy, m_ey.X * vx + m_ey.Y * vy);
        }

        /// <summary>
        /// The yaw a viewer is given (radians counter-clockwise from east) for a heading of the frame (0 is along +X, towards the neighbour; a quarter turn is along +Y). The frame is a reflection, so what is counter-clockwise in it is not
        /// in the world: only the direction matters here, and it is the direction of the heading's vector.
        /// </summary>
        public double GlobalYaw(double frameYaw)
        {
            if (Side == CrossingSide.East)
                return frameYaw;

            double c = Math.Cos(frameYaw), s = Math.Sin(frameYaw);
            return Math.Atan2(c * m_ex.Y + s * m_ey.Y, c * m_ex.X + s * m_ey.X);
        }

        /// <summary>
        /// A place of region A or of its neighbour in the frame, as that region's own metres (x east, y north): <paramref name="along"/> metres along the frame's X from the region's own start (0 to 256: the frame's X in region A, whose start is its edge
        /// away from the border, and the frame's X minus 256 in the neighbour, whose start is the border) and <paramref name="across"/> metres along the frame's Y. It is how a login's start position and a rezzed object's place are given for any side.
        /// </summary>
        public (double X, double Y) Local(bool inNeighbour, double along, double across)
        {
            (double gx, double gy) = ToGlobal(inNeighbour ? RegionSize + along : along, across);
            (int ox, int oy) = inNeighbour ? GridOffset : (0, 0);
            return (gx - ox * RegionSize, gy - oy * RegionSize);
        }
    }
}
