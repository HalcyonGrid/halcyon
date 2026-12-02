/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections;
using XmlRpcCore;
using LibreMetaverse;
using Halcyon.Framework;

namespace Halcyon.Data
{
    /// <summary>
    /// A class which contains information known to the grid server about a region
    /// </summary>
    //[Serializable]
    public class RegionProfileData
    {
        /// <summary>
        /// The name of the region
        /// </summary>
        public string regionName = String.Empty;

        /// <summary>
        /// A 64-bit number combining map position into a (mostly) unique ID
        /// </summary>
        public ulong regionHandle;

        /// <summary>
        /// Grid-specific ID for a region
        /// </summary>
        public UUID UUID;

        /// <summary>
        /// Coordinates of the region
        /// </summary>
        public uint regionLocX;
        public uint regionLocY;
        public uint regionLocZ; // Reserved (round-robin, layers, etc)

        /// <summary>
        /// Authentication secrets
        /// </summary>
        /// <remarks>Not very secure, needs improvement.</remarks>
        public string regionSendKey = String.Empty;
        public string regionRecvKey = String.Empty;
        public string regionSecret = String.Empty;

        /// <summary>
        /// Whether the region is online
        /// </summary>
        public bool regionOnline;

        /// <summary>
        /// Information about the server that the region is currently hosted on
        /// </summary>
        public string serverHostName = String.Empty;
        public uint serverPort;

        public uint httpPort;
        public uint remotingPort;


        /// <summary>
        /// Preformatted URI containing the unresolved external host name and specified port, terminating in a slash.
        /// </summary>
        /// <remarks>See serverHostName and httpPort, but also alternates such as OutsideIP and OutsideIpOrResolvedHostname if you are wanting to make a fast direct connection that doesn't have to go through a DNS resolution at some point later.</remarks>
        public string httpServerURI
        {
            get { return "http://" + serverHostName + ":" + httpPort + "/"; }
        }

        private string _publicUri;

        /// <summary>
        /// The address a viewer reaches this region at when a proxy terminates TLS for it (<c>[Network] public_url</c>, ADR 0030), <c>scheme://host[:port]</c>:
        /// what the region sent in <c>simulator_login</c> as <c>public_uri</c> and the grid server stored in <c>regions.serverURI</c>. Null when the region has
        /// none. It comes from a peer, so anything that is not a valid public address (<see cref="PublicUrlSetting"/>) is taken as none.
        /// </summary>
        public string PublicUri
        {
            get { return _publicUri; }
            set { _publicUri = PublicUrlSetting.TryNormalize(value, out string url, out string _) ? url : null; }
        }

        /// <summary>
        /// What <c>regions.serverURI</c> holds, as a public address, or null. The column was in the schema and unused by this code, and a database migrated from the OpenSim lineage may hold the
        /// region's own <c>http://ip:port/</c> there: that is the private-network address (<see cref="httpServerURI"/>), not a public one, and handing it out as <c>public_uri</c> would hand
        /// a stale address to viewers for a region that never re-registered, so a value equal to it is none. Anything that is not a valid public address is none too.
        /// </summary>
        public static string ReadStoredPublicUri(string stored, string serverHostName, uint httpPort)
        {
            if (!PublicUrlSetting.TryNormalize(stored, out string normalized, out string _))
                return null;

            string legacy = "http://" + serverHostName + ":" + httpPort;
            return String.Equals(normalized, legacy, StringComparison.OrdinalIgnoreCase) ? null : normalized;
        }

        /// <summary>
        /// The base of the seed capability a <b>viewer</b> is handed for this region: <see cref="PublicUri"/> when there is one, else <see cref="httpServerURI"/>.
        /// Calls from one Halcyon process to another use <see cref="httpServerURI"/>.
        /// </summary>
        public string ViewerHttpServerURI
        {
            get { return _publicUri ?? httpServerURI; }
        }

        /// <summary>
        /// Set of optional overrides. Can be used to create non-eulicidean spaces.
        /// </summary>
        public ulong regionNorthOverrideHandle;
        public ulong regionSouthOverrideHandle;
        public ulong regionEastOverrideHandle;
        public ulong regionWestOverrideHandle;

        /// <summary>
        /// Optional: URI Location of the region database
        /// </summary>
        /// <remarks>Used for floating sim pools where the region data is not nessecarily coupled to a specific server</remarks>
        public string regionDataURI = String.Empty;

        /// <summary>
        /// Region Asset Details
        /// </summary>
        public string regionAssetURI = String.Empty;

        public string regionAssetSendKey = String.Empty;
        public string regionAssetRecvKey = String.Empty;

        /// <summary>
        /// Region Userserver Details
        /// </summary>
        public string regionUserURI = String.Empty;

        public string regionUserSendKey = String.Empty;
        public string regionUserRecvKey = String.Empty;

        /// <summary>
        /// Region Map Texture Asset
        /// </summary>
        public UUID regionMapTextureID = new UUID("00000000-0000-1111-9999-000000000006");

        /// <summary>
        /// this particular mod to the file provides support within the spec for RegionProfileData for the
        /// owner_uuid for the region
        /// </summary>
        public UUID owner_uuid = UUID.Zero;

        /// <summary>
        /// Grid-specific original ID for a region after move/split
        /// </summary>
        public UUID originUUID;

        /// <summary>
        /// The Maturity rating of the region
        /// </summary>
        public uint maturity;

        public ProductRulesUse product;   // Unknown, Full, Ocean, Scenic, Plus

        private string _outsideIp;

        /// <summary>
        /// Returns what we consider to be the outside, as in public-facing, IP address for this region
        /// </summary>
        public string OutsideIP
        {
            get 
            {
                return _outsideIp;
            }

            set
            {
                _outsideIp = value;
            }
        }

        /// <summary>
        /// Returns either the explicitly set Outside IP address or the resolved public hostname
        /// </summary>
        public string OutsideIpOrResolvedHostname
        {
            get
            {
                if (_outsideIp != null)
                {
                    return _outsideIp;
                }

                //if the public ip address is not set, we'll resolve the external hostname
                //this allows
                return Util.GetHostFromDNS(serverHostName).ToString();
            }
        }

        public byte AccessLevel
        {
            get { return Util.ConvertMaturityToAccessLevel(maturity); }
        }


        public RegionInfo ToRegionInfo()
        {
            RegionInfo regionInfo = RegionInfo.Create(UUID, regionName, regionLocX, regionLocY, serverHostName, httpPort, serverPort, remotingPort, _outsideIp);
            regionInfo.PublicURI = _publicUri;
            return regionInfo;
        }

        public static RegionProfileData FromRegionInfo(RegionInfo regionInfo)
        {
            if (regionInfo == null)
            {
                return null;
            }

            return Create(regionInfo.RegionID, regionInfo.RegionName, regionInfo.RegionLocX,
                          regionInfo.RegionLocY, regionInfo.ExternalHostName,
                          (uint) regionInfo.ExternalEndPoint.Port, regionInfo.HttpPort, regionInfo.RemotingPort, 
                          regionInfo.AccessLevel, regionInfo.Product, regionInfo.OutsideIP, regionInfo.PublicURI);
        }

        public static RegionProfileData Create(UUID regionID, string regionName, uint locX, uint locY, string externalHostName, 
            uint regionPort, uint httpPort, uint remotingPort, byte access, ProductRulesUse product, string outsideIP, string publicUri = null)
        {
            RegionProfileData regionProfile;
            regionProfile = new RegionProfileData();
            regionProfile.regionLocX = locX;
            regionProfile.regionLocY = locY;
            regionProfile.regionHandle =
                Utils.UIntsToLong((regionProfile.regionLocX * Constants.RegionSize),
                                  (regionProfile.regionLocY*Constants.RegionSize));
            regionProfile.serverHostName = externalHostName;
            regionProfile.serverPort = regionPort;
            regionProfile.httpPort = httpPort;
            regionProfile.remotingPort = remotingPort;

            regionProfile.UUID = regionID;
            regionProfile.regionName = regionName;
            regionProfile.maturity = access;
            regionProfile.product = product;
            regionProfile._outsideIp = outsideIP;
            regionProfile.PublicUri = publicUri;

            return regionProfile;
        }
    }
}
