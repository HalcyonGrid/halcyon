// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using LibreMetaverse;

using Caps = Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Region.ClientStack.LindenUDP
{
    /// <summary>What to do with a <c>TransferRequest</c> for an asset by ID (source type 2).</summary>
    public enum UdpAssetVerdict
    {
        /// <summary>Serve it: the agent's capabilities have no <c>ViewerAsset</c> (or it has none at all).</summary>
        ServeNoViewerAsset,

        /// <summary>Answer with the missing-asset error: the agent has <c>ViewerAsset</c>.</summary>
        RefuseHasViewerAsset,

        /// <summary>Answer with the missing-asset error: the agent is over its rate.</summary>
        RefuseRateLimited,
    }

    /// <summary>
    /// Decides whether an asset-by-id <c>TransferRequest</c> (source type 2) is answered with the asset. Brief 19 retired the path for a viewer that has <c>ViewerAsset</c>
    /// (docs/legacy-viewer-paths.md item 2). One case is still served: the agent's capabilities have no <c>ViewerAsset</c> (or there are none), as when Aperture did not answer at login
    /// (the capabilities are fixed for the session), because a viewer that finds the region offers no <c>ViewerAsset</c> asks over UDP and has no other way to read the asset.
    /// An agent that has <c>ViewerAsset</c> is answered with the missing-asset error, whether or not it has read its capabilities yet. A viewer that decides UDP or HTTP before it has read
    /// them (Cool VL Viewer does, on a grid that looks like OpenSim) is therefore told the asset is missing and has to handle that itself: the region does not work around it.
    /// A request that is served is counted against a per-agent rate (<see cref="LimitPerMinute"/> a minute, <see cref="AgentRateLimiter"/>); one that is refused for another reason is not.
    /// The asset is read through the same store as before, which refuses what it always refused (an OBJECT asset, and a script or a notecard by ID). The old handler had no size limit
    /// of its own and neither has this one.
    /// </summary>
    public sealed class UdpAssetFallback
    {
        /// <summary>The most assets by ID one agent is served over UDP in a minute. A login with a full outfit, gestures and sounds asks for a few hundred.</summary>
        public const int LimitPerMinute = 600;

        private const string ViewerAsset = "ViewerAsset";

        private readonly AgentRateLimiter m_limiter;

        public UdpAssetFallback(TimeProvider time = null)
        {
            m_limiter = new AgentRateLimiter(time ?? TimeProvider.System);
        }

        public UdpAssetVerdict Decide(UUID agent, Caps caps)
        {
            if (caps != null && caps.CapsHandlers.ContainsCap(ViewerAsset))
                return UdpAssetVerdict.RefuseHasViewerAsset;

            return m_limiter.TryTake(agent, LimitPerMinute) ? UdpAssetVerdict.ServeNoViewerAsset : UdpAssetVerdict.RefuseRateLimited;
        }
    }
}
