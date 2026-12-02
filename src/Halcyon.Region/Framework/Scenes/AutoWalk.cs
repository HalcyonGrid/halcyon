// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Globalization;
using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>What an <see cref="AutoWalk"/> says to do on one tick.</summary>
    internal enum AutoWalkOutcome
    {
        /// <summary>Keep going: move along <see cref="AutoWalkStep.Direction"/>.</summary>
        Walking,
        /// <summary>The avatar is within the tolerance of the target: stop.</summary>
        Arrived,
        /// <summary>No progress for <see cref="AutoWalk.StuckSeconds"/>: something is in the way (a wall, a steep slope, the edge of a region with no neighbour). Stop where it stands.</summary>
        Stuck,
        /// <summary>The longest time the walk may take, from its distance, is over: stop.</summary>
        TimedOut,
    }

    internal readonly record struct AutoWalkStep(AutoWalkOutcome Outcome, Vector3 Direction);

    /// <summary>
    /// The click-to-walk of a viewer's "Go here" menu entry (the <c>autopilot</c> generic message, which carries the global position of the target as three decimal strings): the plan of one such walk, and
    /// the decoding of the message. It holds no clock, no physics and no avatar: the caller says where the avatar is and what time it is (seconds on any steady clock), so the rules are testable with a fake one.
    ///
    /// <b>The plan is deliberately dumb.</b> A straight line from where the avatar stands to the target, on the horizontal plane for a walking or running avatar (the target's height is ignored: the ground and
    /// the avatar's own steps decide it) and in three dimensions for a flying one; no path around anything. The region applies the direction as it applies a held movement key (same speed, same physics, same
    /// animations), and ends the walk when this class says so or when the avatar's owner does something that overrides it (a movement key, a sit, a teleport, a crossing, a new walk).
    /// </summary>
    internal sealed class AutoWalk
    {
        /// <summary>How close to the target (horizontally for a walk, in three dimensions for a flight) counts as there, in metres. A viewer's own autopilot stops at about the same.</summary>
        public const double ArrivalTolerance = 0.75;

        /// <summary>The walk is over after this long without getting closer by <see cref="MinimumProgress"/> to the target.</summary>
        public const double StuckSeconds = 3.0;

        /// <summary>The distance, in metres, the avatar must close within <see cref="StuckSeconds"/> to count as making progress.</summary>
        public const double MinimumProgress = 0.25;

        /// <summary>The speed the time limit assumes, in metres a second; the limit allows twice the time this speed needs, so it holds at 1 m/s, below the slowest walk of the gait (1.22 m/s at the shortest legs, ADR physics/0007 item 8).</summary>
        public const double AssumedSpeed = 2.0;

        /// <summary>Added to the time the distance needs, in seconds.</summary>
        public const double TimeMargin = 10.0;

        /// <summary>The longest any walk may last, in seconds.</summary>
        public const double MaximumSeconds = 300.0;

        /// <summary>A target further than this outside the region's square, in metres, is not taken: a nonsense number, not a place a viewer's pick can name (the nearest regions all around are 256 m away).</summary>
        public const double TargetMargin = 512.0;

        public const double MinimumTargetHeight = -100.0;

        public const double MaximumTargetHeight = 5000.0;

        private readonly double m_deadline;
        private double m_best = double.MaxValue;
        private double m_bestAt;
        private bool m_flying;
        private bool m_started;

        /// <summary>Where the walk goes, in region coordinates.</summary>
        public Vector3 Target { get; }

        /// <summary>
        /// Starts a walk from <paramref name="start"/> to <paramref name="target"/> (region coordinates) at time <paramref name="now"/> seconds.
        /// </summary>
        public AutoWalk(Vector3 start, Vector3 target, double now)
        {
            Target = target;
            double dx = target.X - start.X, dy = target.Y - start.Y, dz = target.Z - start.Z;
            double distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            m_deadline = now + Math.Min(MaximumSeconds, distance / AssumedSpeed * 2.0 + TimeMargin);
            m_bestAt = now;
        }

        /// <summary>
        /// Decides what the avatar, at <paramref name="position"/> (region coordinates) at time <paramref name="now"/>, does next; <paramref name="flying"/> is whether it is flying. A change of
        /// <paramref name="flying"/> starts the progress count again, since the measure of distance changes with it.
        /// </summary>
        public AutoWalkStep Step(Vector3 position, double now, bool flying)
        {
            double dx = Target.X - position.X, dy = Target.Y - position.Y, dz = flying ? Target.Z - position.Z : 0.0;
            double distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);

            if (distance <= ArrivalTolerance)
                return new AutoWalkStep(AutoWalkOutcome.Arrived, Vector3.Zero);

            if (now >= m_deadline)
                return new AutoWalkStep(AutoWalkOutcome.TimedOut, Vector3.Zero);

            if (!m_started || flying != m_flying)
            {
                m_started = true;
                m_flying = flying;
                m_best = distance;
                m_bestAt = now;
            }
            else if (distance < m_best - MinimumProgress)
            {
                m_best = distance;
                m_bestAt = now;
            }
            else if (now - m_bestAt >= StuckSeconds)
            {
                return new AutoWalkStep(AutoWalkOutcome.Stuck, Vector3.Zero);
            }

            return new AutoWalkStep(AutoWalkOutcome.Walking, new Vector3((float)(dx / distance), (float)(dy / distance), (float)(dz / distance)));
        }

        /// <summary>
        /// Reads the parameters of an <c>autopilot</c> generic message: three decimal strings, the target's global x, y and z (a viewer writes them with C's <c>%g</c>, so a large coordinate may be in
        /// exponent form, <c>1.00026e+06</c>, and to six digits: that is the viewer's precision, not this reader's). <paramref name="regionX"/> and <paramref name="regionY"/> are the global position of this region's
        /// south-west corner. The target comes back in region coordinates, possibly outside the region (the walk then runs towards the edge); false, with a reason fit for a log line, when the message has fewer than
        /// three parameters, a parameter is not a finite number, or the target is nonsense (more than <see cref="TargetMargin"/> outside the region, or lower or higher than <see cref="MinimumTargetHeight"/> and <see cref="MaximumTargetHeight"/>).
        /// </summary>
        public static bool TryParse(IReadOnlyList<string> args, double regionX, double regionY, out Vector3 target, out string refusal)
        {
            target = Vector3.Zero;
            if (args == null || args.Count < 3)
            {
                refusal = "fewer than three parameters";
                return false;
            }

            if (!TryNumber(args[0], out double x) || !TryNumber(args[1], out double y) || !TryNumber(args[2], out double z))
            {
                refusal = "a parameter is not a finite number";
                return false;
            }

            double localX = x - regionX;
            double localY = y - regionY;
            double size = Constants.RegionSize;
            if (localX < -TargetMargin || localX > size + TargetMargin || localY < -TargetMargin || localY > size + TargetMargin)
            {
                refusal = "the target is too far from this region";
                return false;
            }

            if (z < MinimumTargetHeight || z > MaximumTargetHeight)
            {
                refusal = "the target's height is out of range";
                return false;
            }

            target = new Vector3((float)localX, (float)localY, (float)z);
            refusal = null;
            return true;
        }

        private static bool TryNumber(string text, out double value)
        {
            value = 0.0;
            if (text == null)
                return false;
            return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
        }
    }
}
