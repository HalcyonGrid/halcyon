using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using LibreMetaverse;

namespace Halcyon.Testing
{
    /// <summary>
    /// A grid service for tests that answers region lookups by handle from a function and counts them: <see cref="Lookup"/> returns the region (or null for "no such region") and may throw to
    /// stand for a grid server that cannot be reached. Every other member throws. Give it to a scene with <see cref="TestCommunicationsManager.UseGridService"/>.
    /// </summary>
    public sealed class FakeGridServices : IGridServices
    {
        private int m_lookups;

        /// <summary>The answer to a lookup by handle. Null (the default) is "no such region".</summary>
        public Func<ulong, RegionInfo> Lookup { get; set; } = handle => null;

        /// <summary>The number of lookups by handle made.</summary>
        public int Lookups => System.Threading.Volatile.Read(ref m_lookups);

        public RegionInfo RequestNeighbourInfo(ulong regionHandle)
        {
            System.Threading.Interlocked.Increment(ref m_lookups);
            return Lookup(regionHandle);
        }

        /// <summary>The handles <see cref="ForgetRegionAddress"/> was called for, in order.</summary>
        public System.Collections.Concurrent.ConcurrentQueue<ulong> Forgotten { get; } = new System.Collections.Concurrent.ConcurrentQueue<ulong>();

        public void ForgetRegionAddress(ulong regionHandle) { Forgotten.Enqueue(regionHandle); }

        public void ForgetRegionAddressUnlessItIs(ulong regionHandle, string externalHostName, uint httpPort) { }

        /// <summary>What <see cref="ForgetRefusedRegionAddress"/> answers (a test sets what the grid's record would do).</summary>
        public bool ForgetRefusedAnswer { get; set; } = true;

        public bool ForgetRefusedRegionAddress(ulong regionHandle, string externalHostName, uint httpPort) { return ForgetRefusedAnswer; }

        public string gdebugRegionName { get; set; }
        public bool RegionLoginsEnabled { get; set; }
        public RegionCommsListener RegisterRegion(RegionInfo regionInfos) { throw new NotSupportedException(); }
        public bool DeregisterRegion(RegionInfo regionInfo) { throw new NotSupportedException(); }
        public List<SimpleRegionInfo> RequestNeighbours(uint x, uint y) { throw new NotSupportedException(); }
        public Task<List<SimpleRegionInfo>> RequestNeighbors2Async(uint x, uint y, int maxDD) { throw new NotSupportedException(); }
        public bool HasNeighbour(uint x, uint y, uint nx, uint ny) { throw new NotSupportedException(); }
        public RegionInfo RequestNeighbourInfo(UUID regionID) { throw new NotSupportedException(); }
        public RegionInfo RequestNeighbourInfo(string name) { throw new NotSupportedException(); }
        public RegionInfo RequestClosestRegion(string regionName) { throw new NotSupportedException(); }
        public Dictionary<string, string> GetGridSettings() { throw new NotSupportedException(); }
        public List<MapBlockData> RequestNeighbourMapBlocks(int minX, int minY, int maxX, int maxY) { throw new NotSupportedException(); }
        /// <summary>The answer to a land lookup by position (a teleport asks for the parcels at both ends). Unset, it throws.</summary>
        public Func<ulong, uint, uint, LandData> LandAt { get; set; }

        public LandData RequestLandData(ulong regionHandle, uint x, uint y) { if (LandAt == null) throw new NotSupportedException(); return LandAt(regionHandle, x, y); }
        public LandData RequestLandData(ulong regionHandle, int localLandID) { throw new NotSupportedException(); }
        public List<RegionInfo> RequestNamedRegions(string name, int maxNumber) { throw new NotSupportedException(); }
    }
}
