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
        /// <summary>Serve it: the agent has not fetched its seed capability yet, within the grace period.</summary>
        ServeBeforeCapabilities,

        /// <summary>Serve it: the agent's capabilities have no <c>ViewerAsset</c> (or it has none at all).</summary>
        ServeNoViewerAsset,

        /// <summary>Answer with the missing-asset error: the agent has <c>ViewerAsset</c> and knows it.</summary>
        RefuseHasViewerAsset,

        /// <summary>Answer with the missing-asset error: the agent is over its rate.</summary>
        RefuseRateLimited,
    }

    /// <summary>
    /// Decides whether an asset-by-id <c>TransferRequest</c> (source type 2) is answered with the asset. Brief 19 retired the path for a viewer that has <c>ViewerAsset</c>
    /// (docs/legacy-viewer-paths.md item 2), but two viewers decide "UDP or HTTP" before they know what the region offers: Cool VL Viewer when it queues the request (the capability
    /// list is empty until the seed has been read, and it asks for terrain assets and wearables before that) and Firestorm when the region offers no <c>ViewerAsset</c> (Aperture
    /// did not answer at login: the capabilities are fixed for the session). Neither retries over HTTP. So the path is open for exactly those two cases and shut for every other:
    /// <list type="bullet">
    /// <item>the agent's capabilities have no <c>ViewerAsset</c> (or there are none): always;</item>
    /// <item>the agent has not fetched its seed capability yet and its capabilities are less than <see cref="GracePeriod"/> old.</item>
    /// </list>
    /// An agent that has read its capabilities and has <c>ViewerAsset</c> is answered with the missing-asset error, as before. A request that is served is counted against a per-agent
    /// rate (<see cref="LimitPerMinute"/> a minute, <see cref="AgentRateLimiter"/>); one that is refused for another reason is not. The asset is read through the same store as before,
    /// which refuses what it always refused (an OBJECT asset, and a script or a notecard by ID). The old handler had no size limit of its own and neither has this one.
    /// </summary>
    public sealed class UdpAssetFallback
    {
        /// <summary>How long after the capabilities were made an agent that has not asked for them is still taken to be on its way to asking.</summary>
        public static readonly TimeSpan GracePeriod = TimeSpan.FromSeconds(60);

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
            UdpAssetVerdict eligible;
            if (caps == null || !caps.CapsHandlers.ContainsCap(ViewerAsset))
                eligible = UdpAssetVerdict.ServeNoViewerAsset;
            else if (!caps.SeedFetched && caps.Age < GracePeriod)
                eligible = UdpAssetVerdict.ServeBeforeCapabilities;
            else
                return UdpAssetVerdict.RefuseHasViewerAsset;

            return m_limiter.TryTake(agent, LimitPerMinute) ? eligible : UdpAssetVerdict.RefuseRateLimited;
        }
    }
}
