using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using LibreMetaverse;

namespace Halcyon.Physics
{
    /// <summary>
    /// The physics engine's metrics (ADR 0038, docs/metrics.md, the <c>Halcyon.Physics</c> meter). Every instrument carries <c>halcyon.region.id</c>, the process's regions being the one attribute that
    /// may hold an ID. The observable instruments are made once per process, here, and their callbacks read the live scenes' own fields (an <see cref="AirCadence"/> interval): nothing locked and no call
    /// into the scene (ADR 0038 point 6). A scene registers when it starts and is removed when it closes, so a closed region's series stop.
    /// </summary>
    public static class PhysicsMetrics
    {
        public const string MeterName = "Halcyon.Physics";

        private static readonly Meter Meter = new Meter(MeterName, typeof(PhysicsMetrics).Assembly.GetName().Version?.ToString());

        /// <summary>The scenes of this process that are running, by region ID.</summary>
        private static readonly ConcurrentDictionary<UUID, JoltScene> Live = new ConcurrentDictionary<UUID, JoltScene>();

        public static readonly ObservableGauge<int> AirInterval = Meter.CreateObservableGauge<int>(
            "halcyon.physics.air.interval", ObserveAirInterval, "{step}",
            "How often the air model's forces are applied: 1, 2, 4 or 8 steps; it doubles when the physics frame overruns its budget and halves when there is room");

        public static readonly ObservableCounter<long> AvatarClimbs = Meter.CreateObservableCounter<long>(
            "halcyon.physics.avatar.climbs", ObserveAvatarClimbs, "{climb}",
            "Climbs of avatars onto ledges (ADR physics/0009) since the region started, by outcome: climbed (arrived on the top), aborted (let go: blocked, knocked off, flight, a sit, a teleport, a crossing) and refused (a ledge was found and the climb refused: too high, no room to stand, the way blocked, a moving or light top, an avatar in the way, the cooldown)");

        internal static void Register(JoltScene scene)
        {
            Live[scene.RegionID] = scene;
        }

        /// <summary>Removes a scene's entry: its series stop. Only the entry that was registered is removed, not a restarted region's new one.</summary>
        internal static void Unregister(JoltScene scene)
        {
            Live.TryRemove(new KeyValuePair<UUID, JoltScene>(scene.RegionID, scene));
        }

        private static IEnumerable<Measurement<long>> ObserveAvatarClimbs()
        {
            try
            {
                List<Measurement<long>> measurements = new List<Measurement<long>>(Live.Count * 3);
                foreach (KeyValuePair<UUID, JoltScene> scene in Live)
                {
                    string region = scene.Key.ToString();
                    measurements.Add(new Measurement<long>(scene.Value.ClimbCount(ClimbOutcome.Climbed), new KeyValuePair<string, object>("halcyon.region.id", region), new KeyValuePair<string, object>("outcome", "climbed")));
                    measurements.Add(new Measurement<long>(scene.Value.ClimbCount(ClimbOutcome.Aborted), new KeyValuePair<string, object>("halcyon.region.id", region), new KeyValuePair<string, object>("outcome", "aborted")));
                    measurements.Add(new Measurement<long>(scene.Value.ClimbCount(ClimbOutcome.Refused), new KeyValuePair<string, object>("halcyon.region.id", region), new KeyValuePair<string, object>("outcome", "refused")));
                }

                return measurements;
            }
            catch (Exception)
            {
                // a metrics fault never reaches the exporter's thread as an exception (ADR 0038 point 6)
                return Array.Empty<Measurement<long>>();
            }
        }

        private static IEnumerable<Measurement<int>> ObserveAirInterval()
        {
            try
            {
                List<Measurement<int>> measurements = new List<Measurement<int>>(Live.Count);
                foreach (KeyValuePair<UUID, JoltScene> scene in Live)
                {
                    measurements.Add(new Measurement<int>(scene.Value.AirCadence.Interval, new KeyValuePair<string, object>("halcyon.region.id", scene.Key.ToString())));
                }

                return measurements;
            }
            catch (Exception)
            {
                // a metrics fault never reaches the exporter's thread as an exception (ADR 0038 point 6)
                return Array.Empty<Measurement<int>>();
            }
        }
    }
}
