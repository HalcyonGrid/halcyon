using System.Collections.Generic;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Region.Framework.Connection;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The region left, for the tests of a ride that takes its standing riders along (ADR 0050 points 6 to 8, handoff brief 63d-c stage C5): the rig of <see cref="RideRig"/> with a deck that reaches over the east line
    /// (8 m long, its root at x = 253, so that it spans 249 to 257) and riders standing on it, each with the connection of an avatar that is fully in the region (a rider that is not established cannot leave).
    /// </summary>
    public abstract class RideAlongRig : RideRig
    {
        /// <summary>The parcel at the neighbour's west edge (<see cref="AccessCopyWorld.Band"/>) is over these cells.</summary>
        protected const float Y = AccessCopyWorld.Y;

        protected SceneObjectGroup Deck;

        protected static float DeckTop { get { return AccessCopyWorld.Z; } }

        protected void MakeTheDeck(float length = 8f, Quaternion? rotation = null)
        {
            Deck = MakeDeck(new Vector3(253f, Y, DeckTop), new Vector3(length, 6f, 0.5f), rotation);
        }

        /// <summary>The connection and the flags of an avatar that is fully in the region, as a logged-in one has once its viewer has settled.</summary>
        protected static void Establish(ScenePresence presence)
        {
            typeof(AvatarConnection).GetField("_state", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(presence.Connection, AvatarConnectionState.Established);
            presence.AgentInRegion = AgentInRegionFlags.FullyInRegion;
        }

        /// <summary>A rider standing on the deck <paramref name="east"/> metres east of its root and <paramref name="north"/> metres north of it, established, and riding it.</summary>
        protected ScenePresence StandOnTheDeck(float east, float north = 0f, MockClientAPI client = null)
        {
            ScenePresence rider = MakeRoot(client ?? new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = Scene }, new Vector3(253f + east, Y + north, DeckTop + 1.25f));
            Seconds(1.5f);
            Establish(rider);
            rider.UpdateRide();
            Assert.That(rider.RidingGroupId, Is.EqualTo(Deck.UUID), "the setup: the rider stands on the deck and rides it");
            return rider;
        }

        /// <summary>The region to the east as the scene knows it.</summary>
        protected SimpleRegionInfo East
        {
            get { return Scene.SurroundingRegions.GetKnownNeighborByHandle(Neighbour.Handle); }
        }

        /// <summary>The riders the deck takes along into the east region, as the crossing finds them.</summary>
        protected List<StandingRider> Collect()
        {
            return Scene.CollectStandingRiders(Deck, East);
        }
    }
}
