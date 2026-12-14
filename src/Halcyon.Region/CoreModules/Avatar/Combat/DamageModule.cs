// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Concurrent;
using System.Reflection;
using System.Threading;
using Halcyon.Configuration;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using log4net;

namespace Halcyon.Region.CoreModules.Avatar.Combat
{
    /// <summary>
    /// The region's damage: an inbox any thread posts to, and the region's frame, which alone changes an avatar's health, tells its viewer and runs a death (handoff brief 123 item B6, ADR scripting/0010).
    /// One module for each region; it replaces <c>CombatModule</c>.
    /// <para>
    /// An event is applied on the frame, never on the thread that posted it, and each gate is asked again then: the target is a root avatar of this region (not a child, not provisional or held), it is not invulnerable
    /// (it receives nothing, not even a heal), damage is on where it stands (<see cref="DamageRules.IsOnAt"/>) and no ban stops it (<see cref="DamageRules.BansStopDamage"/>, Amendment A4). An amount that is not a number
    /// is ignored, and health stays from 0 to 100. A death is health going from above 0 to 0, once; its four steps are in <see cref="RunDeath"/>.
    /// </para>
    /// <para>
    /// The viewer is told its avatar's health with <c>SendHealth</c> when the whole number changes, at most four times a second, and only for an avatar below 100 (the module keeps a set of those, which a health below
    /// 100 puts the avatar in and a full health takes it out of): a healthy avatar costs nothing.
    /// </para>
    /// </summary>
    public sealed partial class DamageModule : IRegionModule
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The text Second Life's viewers count a death by (they look for it in the alert), sent when the avatar is sent home.</summary>
        public const string DeathAlert = "You died and have been teleported to your home location";

        /// <summary>The most events that wait for the next frame; more are dropped (and logged once a second at most). A frame applies them all, so only a flood from a broken script can fill it.</summary>
        internal const int MaxInbox = 4096;

        private Scene m_scene;
        private readonly ConcurrentQueue<DamageEvent> m_inbox = new ConcurrentQueue<DamageEvent>();
        private int m_inboxCount;
        private long m_lastDropLog;

        /// <summary>What the module has told an avatar's viewer: the whole number of the last health sent (100 for an avatar the viewer thinks is full) and when.</summary>
        private sealed class Watched
        {
            public readonly ScenePresence Presence;
            public int LastWhole = 100;
            public long LastSentAt;
            public bool HasSent;

            public Watched(ScenePresence presence) { Presence = presence; }
        }

        private readonly ConcurrentDictionary<UUID, Watched> m_watch = new ConcurrentDictionary<UUID, Watched>();

        /// <summary>A seam for a test: sends an avatar home (the default is the scene's teleport home, which also removes a bot).</summary>
        internal Action<ScenePresence> SendHomeSeam;

        /// <summary>A seam for a test: moves an avatar to a place of this region, with the way it looks (the default is a teleport within the region).</summary>
        internal Action<ScenePresence, Vector3, Vector3> SendToPlaceSeam;

        /// <summary>Raised on the region's frame for each event applied, after the health changed and before a death runs.</summary>
        internal event Action<DamageEvent> EventApplied;

        public void Initialize(Scene scene, IConfigSource config)
        {
            m_scene = scene;
            scene.Damage = this;
            scene.EventManager.OnFrame += Tick;
        }

        public void PostInitialize()
        {
        }

        public void Close()
        {
            Scene scene = m_scene;
            if (scene == null)
                return;

            scene.EventManager.OnFrame -= Tick;
            if (ReferenceEquals(scene.Damage, this))
                scene.Damage = null;

            while (m_inbox.TryDequeue(out _))
            {
            }
            Volatile.Write(ref m_inboxCount, 0);
            DrainCollisions();
            m_logLines.Clear();
            m_windows.Clear();
            m_watch.Clear();
            lock (m_throttle)
                m_throttle.Clear();
            m_scene = null;
        }

        public string Name
        {
            get { return "DamageModule"; }
        }

        public bool IsSharedModule
        {
            get { return false; }
        }

        /// <summary>Hands the module an event. Safe from any thread; nothing changes until the region's next frame.</summary>
        public void Post(DamageEvent damage)
        {
            if (damage == null || m_scene == null)
                return;

            // An amount of 0 changes nothing and nobody is asked about it: it is not worth a slot, a post to a script or a place in the log (review of the damage build, H2).
            if (damage.Amount == 0f)
                return;

            if (Interlocked.Increment(ref m_inboxCount) > MaxInbox)
            {
                Interlocked.Decrement(ref m_inboxCount);
                m_scene.StatsReporter?.Measurements.DamageDropped(DamageDropReason.InboxFull);
                LogDropped();
                return;
            }

            m_inbox.Enqueue(damage);
        }

        /// <summary>Puts an avatar whose health is below 100 in the set the frame tells the viewer about.</summary>
        internal void Watch(ScenePresence presence)
        {
            m_watch.AddOrUpdate(presence.UUID, key => new Watched(presence), (key, existing) => ReferenceEquals(existing.Presence, presence) ? existing : new Watched(presence));
        }

        private void LogDropped()
        {
            long now = Environment.TickCount64;
            long last = Interlocked.Exchange(ref m_lastDropLog, now);
            if (now - last >= 1000)
                m_log.WarnFormat("[DAMAGE]: more than {0} damage events wait in region {1}: the newest are dropped", MaxInbox, m_scene?.RegionInfo.RegionName);
        }

        /// <summary>One frame of the module: the events posted so far are applied, the viewers told, the deaths run.</summary>
        internal void Tick()
        {
            Scene scene = m_scene;
            if (scene == null)
                return;

            long now = scene.DamageClock();

            // The touches the physics thread posted: a delivery puts its damage event in the inbox, so the frame takes it below.
            RunCollisions(scene);

            // The events that were waiting when the frame began: one posted while this runs waits for the next.
            int waiting = Volatile.Read(ref m_inboxCount);
            for (int i = 0; i < waiting && m_inbox.TryDequeue(out DamageEvent damage); i++)
            {
                Interlocked.Decrement(ref m_inboxCount);
                try
                {
                    Enqueue(scene, damage);
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    m_log.ErrorFormat("[DAMAGE]: an event for {0} could not be queued ({1}): dropped", damage.Target, e.GetType().Name);
                }
            }

            RunTargets(scene, now);
            SayLog(scene, now, force: false);
            PruneThrottle(now);
            PruneWindows(now);
            TellViewers(scene, now);
        }

        /// <summary>
        /// Applies one event to an avatar with the amount the scripts left (ADR scripting/0010 points 2, 6 and 10 and Amendments A1 and A4): every gate is asked again now, as the scripts took time. True when it was applied (the health
        /// changed or stayed as it was), and <paramref name="killed"/> when it took the health from above 0 to 0: the death itself is run by the caller, after the batch's <c>final_damage</c>.
        /// </summary>
        private bool TryApply(Scene scene, DamageEvent damage, float amount, out bool killed)
        {
            killed = false;
            if (float.IsNaN(amount) || float.IsInfinity(amount))
                return false;

            ScenePresence target = scene.GetScenePresence(damage.Target);
            if (target == null || target.IsChildAgent || !target.CanBeDamaged || target.IsInvulnerable || DamageRules.OwnerIsInvulnerable(scene, damage.SourceOwner))
                return false;

            Vector3 where = target.AbsolutePosition;
            if (!DamageRules.IsOnAt(scene, where) || DamageRules.BansStopDamage(scene, target.UUID, where, damage.SourceOwner))
                return false;

            SceneObjectPart seat = target.GetSitTargetPart();
            if (seat != null && seat.SitNoDamage)
                return false;

            float before = target.Health;
            float after = Math.Max(0f, Math.Min(DamageRules.MaxHealth, before - amount));
            target.Health = after;

            scene.StatsReporter?.Measurements.DamageCounted(damage.Source);
            EventApplied?.Invoke(damage.WithAmount(amount));

            killed = before > 0f && after <= 0f;
            return true;
        }

        /// <summary>
        /// A death (ADR scripting/0010 point 10), in this order: the combat log says the death (at once), <c>on_death</c> goes to each attachment part with a handler, health is restored when the region says so (and the viewer told, at once), invulnerability
        /// starts when the region's time is more than 0, and the region's death action runs.
        /// </summary>
        private void RunDeath(Scene scene, ScenePresence dead, DamageEvent killer, long now)
        {
            scene.StatsReporter?.Measurements.DeathCounted();
            RegionCombatSettings settings = scene.CombatSettings;

            LogDeath(scene, dead, killer, now);

            PostOnDeath(scene, dead);

            if (settings.RestoreHealth)
            {
                dead.Health = DamageRules.MaxHealth;
                Tell(dead, DamageRules.MaxHealth, now, force: true);
            }

            if (settings.InvulnerabilityTime > 0.0)
                dead.StartInvulnerability((int)Math.Min(settings.InvulnerabilityTime * 1000.0, 3_600_000.0));

            // An avatar that is on its way somewhere takes nothing and dies no more until it has gone or the grace ends: one death for a life. A scripted respawn (action 3) sends nothing, so it has none.
            if (settings.DeathAction != 3)
                dead.StartDeathAction(DamageRules.DeathActionGraceMilliseconds);

            switch (settings.DeathAction)
            {
                case 1:
                    SendToLandingPoint(scene, dead);
                    break;
                case 2:
                    SendToTelehub(scene, dead);
                    break;
                case 3:
                    break;
                default:
                    SendHome(scene, dead);
                    break;
            }
        }

        private static void PostOnDeath(Scene scene, ScenePresence dead)
        {
            IScriptModule[] engines = scene.RequestModuleInterfaces<IScriptModule>();
            if (engines == null || engines.Length == 0)
                return;

            foreach (SceneObjectGroup attachment in dead.GetAttachments())
            {
                attachment.ForEachPart(part =>
                {
                    if ((part.ScriptEvents & ScriptEvents.on_death) == 0)
                        return;

                    foreach (IScriptModule engine in engines)
                        engine?.PostObjectEvent(part.LocalId, "on_death", new object[0]);
                });
            }
        }

        /// <summary>Death action 0, and what the others fall back to: the alert the viewers know, then home (a bot is removed from the region, as it was when it was sent home).</summary>
        private void SendHome(Scene scene, ScenePresence dead)
        {
            dead.ControllingClient.SendAgentAlertMessage(DeathAlert, true);

            if (SendHomeSeam != null)
            {
                SendHomeSeam(dead);
                return;
            }

            // A teleport asks the user and grid services and may wait for a neighbour: not on the frame (a bot's removal asks nothing).
            if (dead.IsBot)
            {
                scene.TeleportClientHome(dead.UUID, dead.ControllingClient);
                return;
            }

            UUID id = dead.UUID;
            IClientAPI client = dead.ControllingClient;
            Util.FireAndForget(delegate (object o) { scene.TeleportClientHome(id, client); });
        }

        /// <summary>Death action 1: the landing point of the parcel the avatar died on, when it has one; home when it has not.</summary>
        private void SendToLandingPoint(Scene scene, ScenePresence dead)
        {
            Vector3 where = dead.AbsolutePosition;
            ILandObject parcel = dead.IsBot ? null : scene.LandChannel?.GetLandObject(Math.Clamp(where.X, 0f, 255.99f), Math.Clamp(where.Y, 0f, 255.99f));
            if (parcel != null && parcel.landData.LandingType == Halcyon.Region.Framework.Scenes.LandingType.LandingPoint && parcel.landData.UserLocation != Vector3.Zero)
                SendToPlace(scene, dead, parcel.landData.UserLocation, parcel.landData.UserLookAt);
            else
                SendHome(scene, dead);
        }

        /// <summary>Death action 2: the region's telehub, at one of its spawn points when it has any (they are offsets from the telehub, in the world frame); home when the region has no telehub.</summary>
        private void SendToTelehub(Scene scene, ScenePresence dead)
        {
            Telehub hub = dead.IsBot ? null : scene.StorageManager?.EstateDataStore?.FindTelehub(scene.RegionInfo.RegionID);
            if (hub == null)
            {
                SendHome(scene, dead);
                return;
            }

            Vector3 place = hub.TelehubLoc;
            if (hub.SpawnPos != null && hub.SpawnPos.Count > 0)
                place = hub.SpawnRegionPosition(hub.SpawnPos[Util.RandomClass.Next(0, hub.SpawnPos.Count)]);

            SendToPlace(scene, dead, place, Vector3.UnitX * hub.TelehubRot);
        }

        private void SendToPlace(Scene scene, ScenePresence dead, Vector3 place, Vector3 lookAt)
        {
            if (SendToPlaceSeam != null)
            {
                SendToPlaceSeam(dead, place, lookAt);
                return;
            }

            // Not the flags of a teleport by location: those send a visitor to a parcel's landing point or the telehub instead of where it asked to go.
            Util.FireAndForget(delegate (object o)
            {
                scene.RequestTeleportToLocation(dead, scene.RegionInfo.RegionHandle, place, lookAt, TeleportFlags.ViaHome | TeleportFlags.DisableCancel);
            });
        }

        /// <summary>
        /// Tells each avatar of the set its viewer, when the whole number of its health is no longer the one the viewer was told, and not oftener than every <see cref="DamageRules.HealthMessageIntervalMilliseconds"/>;
        /// an avatar whose health is full and told so leaves the set, and one that left the region does too.
        /// </summary>
        private void TellViewers(Scene scene, long now)
        {
            foreach (var pair in m_watch)
            {
                Watched entry = pair.Value;
                ScenePresence presence = entry.Presence;
                if (!ReferenceEquals(scene.GetScenePresence(pair.Key), presence))
                {
                    m_watch.TryRemove(pair.Key, out _);
                    continue;
                }

                if (presence.IsChildAgent || presence.IsProvisionalRoot)
                    continue;

                float health = presence.Health;
                int whole = (int)Math.Floor(health);
                if (whole != entry.LastWhole && (!entry.HasSent || now - entry.LastSentAt >= DamageRules.HealthMessageIntervalMilliseconds))
                {
                    Tell(presence, health, now, force: false);
                }
                else if (health >= DamageRules.MaxHealth && entry.LastWhole == 100)
                {
                    m_watch.TryRemove(pair.Key, out _);
                }
            }
        }

        /// <summary>Sends the avatar's viewer its health and notes what it was told (a forced one, at a death, is not held back by the rate).</summary>
        private void Tell(ScenePresence presence, float health, long now, bool force)
        {
            Watched entry = m_watch.GetOrAdd(presence.UUID, key => new Watched(presence));
            if (!ReferenceEquals(entry.Presence, presence))
                return;

            try
            {
                presence.ControllingClient.SendHealth(health);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.DebugFormat("[DAMAGE]: the health of {0} could not be sent ({1})", presence.UUID, e.GetType().Name);
            }
            entry.LastWhole = (int)Math.Floor(health);
            entry.LastSentAt = now;
            entry.HasSent = true;
        }
    }
}
