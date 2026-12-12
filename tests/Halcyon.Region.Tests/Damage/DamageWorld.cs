using System;
using System.Collections.Generic;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Avatar.Combat;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;

namespace Halcyon.Region.Tests.Damage
{
    /// <summary>
    /// A region for the tests of damage and health (handoff brief 123 item B6 stage 2): a flat ground with the real land channel (<see cref="PrivacyWorld"/>), avatars that are roots with a viewer that records
    /// what it is sent, the region's damage module with a clock the test moves, and the old and new damage settings both on (so that damage is on wherever the test says).
    /// </summary>
    public sealed class DamageWorld : IDisposable
    {
        public readonly PrivacyWorld World;
        public readonly DamageModule Module;

        /// <summary>The module's clock, milliseconds: the test moves it with <see cref="Advance"/>.</summary>
        public long Now = 1_000_000;

        public Scene Scene { get { return World.Scene; } }

        public DamageWorld(bool entireRegion = true, bool oldSetting = true, uint x = 1000, uint y = 1000, IRegionDataStore store = null)
        {
            World = store == null ? new PrivacyWorld(x, y) : new PrivacyWorld(x, y, store);
            Scene.Permissions.OnBypassPermissions += () => false;   // the test scene bypasses every permission; a ban counts
            Scene.DamageClock = () => Now;
            Scene.RegionInfo.RegionSettings.AllowDamage = oldSetting;
            Scene.ChangeCombatSettings(s => s.EntireRegionDamage = entireRegion);
            Module = new DamageModule();
            Module.Initialize(Scene, new Halcyon.Configuration.ConfigSource());
        }

        public void Dispose()
        {
            Module.Close();
            World.Dispose();
        }

        public PrivacyWorld.Avatar Avatar(float x = 128f, float y = 128f, float z = PrivacyWorld.Ground + 1f)
        {
            PrivacyWorld.Avatar avatar = World.AddAvatar(new Vector3(x, y, z));
            avatar.Viewer.OnHealthSent = h => Sent.Add((Now, avatar.Id, h));
            return avatar;
        }

        /// <summary>Every health message any avatar of the world was sent: when (the module's clock), who and what.</summary>
        public readonly List<(long At, UUID Avatar, float Health)> Sent = new List<(long, UUID, float)>();

        public void Settings(Action<RegionCombatSettings> change)
        {
            Scene.ChangeCombatSettings(change);
        }

        public void Advance(long milliseconds)
        {
            Now += milliseconds;
        }

        public void Tick()
        {
            Module.Tick();
        }

        /// <summary>The parcel at a point, as the land channel has it.</summary>
        public ILandObject ParcelAt(float x, float y)
        {
            return Scene.LandChannel.GetLandObject(x, y);
        }

        /// <summary>Turns the damage flag of the parcel at a point on or off (what "Safe (no damage)" unticked is).</summary>
        public void ParcelDamage(float x, float y, bool on)
        {
            ILandObject parcel = ParcelAt(x, y);
            if (on)
                parcel.landData.Flags |= (uint)ParcelFlags.AllowDamage;
            else
                parcel.landData.Flags &= ~(uint)ParcelFlags.AllowDamage;
        }

        private uint m_nextSeatId = 70100;

        /// <summary>An avatar with a body in the region's physics, standing: the presence and its viewer.</summary>
        public (ScenePresence Presence, MockClientAPI Client) BodyAvatar()
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), Scene = Scene };
            ScenePresence presence = ControlsTestKit.Present(Scene, client, child: false);
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            presence.AbsolutePosition = new Vector3(100f, 128f, 30f);
            presence.AddToPhysicalScene(false);
            return (presence, client);
        }

        /// <summary>A seat with a sit target.</summary>
        public SceneObjectPart Seat()
        {
            SceneObjectPart seat = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(100f, 128f, 25f), Quaternion.Identity, Vector3.Zero, false) { Name = "seat", LocalId = m_nextSeatId++ };
            Scene.AddNewSceneObject(new SceneObjectGroup(seat), false);
            seat.SetSitTarget(true, new Vector3(0f, 0f, 0.5f), Quaternion.Identity, false);
            return seat;
        }

        /// <summary>The avatar sits on the seat, as its viewer's sit request does.</summary>
        public void Sit(ScenePresence presence, MockClientAPI client, SceneObjectPart seat)
        {
            presence.HandleAgentRequestSit(client, client.AgentId, seat.UUID, Vector3.Zero);
            NUnit.Framework.Assert.That(presence.GetPosInfo().Parent, NUnit.Framework.Is.SameAs(seat), "the avatar sits");
        }

        /// <summary>An avatar sitting on a seat of its own.</summary>
        public (ScenePresence Presence, MockClientAPI Client, SceneObjectPart Seat) SeatedAvatar()
        {
            (ScenePresence presence, MockClientAPI client) = BodyAvatar();
            SceneObjectPart seat = Seat();
            Sit(presence, client, seat);
            return (presence, client, seat);
        }

        /// <summary>A hit on an avatar from a source (a prim of the world, or nothing), posted and applied by one frame.</summary>
        public void Hit(PrivacyWorld.Avatar target, float amount, DamageSource source = DamageSource.Script, int type = 0, UUID? owner = null, UUID? part = null)
        {
            Module.Post(new DamageEvent
            {
                Target = target.Id, Amount = amount, OriginalAmount = amount, Type = type, Source = source,
                SourceOwner = owner ?? UUID.Zero, SourcePart = part ?? UUID.Zero,
            });
            Tick();
        }
    }
}
