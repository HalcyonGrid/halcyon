// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using log4net;

namespace Halcyon.Region.CoreModules.World.MapNotices
{
    /// <summary>
    /// Tells a map service what changed in the region (handoff brief 123 item M1, docs/map-change-notices.md). Off unless <c>[MapNotices] base_url</c> and a key are set. One instance for each region:
    /// it listens to the scene's three events (a map change was made, objects were stored, the region is online), keeps the region's pending changes in a <see cref="MapNoticeSender"/> and leaves
    /// the rest to that sender's background work. Nothing here waits for the network except the stop at <see cref="RemoveRegion"/>, which has a short time-out.
    /// </summary>
    public class MapNoticeModule : INonSharedRegionModule
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private Scene m_scene;
        private MapNoticeSender m_sender;

        /// <summary>What the region shares with the other regions of the process; a test gives its own.</summary>
        internal MapNoticeShared Shared { get; set; } = MapNoticeShared.Process;

        /// <summary>The settings, or null when the module is off. A test may change the times after <see cref="Initialize"/>.</summary>
        internal MapNoticeSettings Settings { get; private set; }

        public string Name { get { return "MapNoticeModule"; } }

        public Type ReplaceableInterface { get { return null; } }

        public void Initialize(IConfigSource source)
        {
            Settings = MapNoticeSettings.Read(source, out string problem);
            if (problem != null)
                Shared.LogOnce("settings", MapNoticeShared.Level.Error, "[MAPNOTICE] " + problem);
        }

        public void AddRegion(Scene scene)
        {
            if (Settings == null)
                return;

            m_scene = scene;
            m_sender = new MapNoticeSender(scene.RegionInfo.RegionID.Guid, Settings, Shared);
            scene.EventManager.OnMapTileTainted += OnMapTileTainted;
            scene.EventManager.OnObjectsStored += OnObjectsStored;
            scene.EventManager.OnRegionOnline += OnRegionOnline;
        }

        public void RegionLoaded(Scene scene)
        {
        }

        /// <summary>The region leaves (shutdown, or the admin API's offline): the stop notice is sent, and the call returns by the stop time-out at the latest.</summary>
        public void RemoveRegion(Scene scene)
        {
            Detach();
            MapNoticeSender sender = m_sender;
            m_sender = null;
            try
            {
                sender?.Stop();
            }
            catch (Exception e)
            {
                // The region's close is not held up, or failed, by a notice.
                m_log.DebugFormat("[MAPNOTICE] The stop notice failed ({0})", e.GetType().Name);
            }
        }

        public void Close()
        {
            Detach();
            MapNoticeSender sender = m_sender;
            m_sender = null;
            sender?.Dispose();
        }

        private void Detach()
        {
            Scene scene = m_scene;
            m_scene = null;
            if (scene == null)
                return;
            scene.EventManager.OnMapTileTainted -= OnMapTileTainted;
            scene.EventManager.OnObjectsStored -= OnObjectsStored;
            scene.EventManager.OnRegionOnline -= OnRegionOnline;
        }

        // The three handlers run on the thread that made the change, which may be the frame thread: each notes the change and returns. None throws into the region.

        private void OnMapTileTainted(WorldMapTaintReason reason, int pcode)
        {
            try
            {
                MapNoticeSender sender = m_sender;
                if (sender == null)
                    return;
                switch (reason)
                {
                    case WorldMapTaintReason.TerrainElevationChange:
                        sender.Add(MapChange.TerrainElevation);
                        break;
                    case WorldMapTaintReason.TerrainTextureChange:
                        sender.Add(MapChange.TerrainTexture);
                        break;
                    case WorldMapTaintReason.EnvironmentChange:
                        sender.Add(MapChange.Environment);
                        break;
                    case WorldMapTaintReason.PrimChange:
                        sender.NotePrim(pcode);
                        break;
                }
            }
            catch (Exception e)
            {
                m_log.DebugFormat("[MAPNOTICE] A change was not noted ({0})", e.GetType().Name);
            }
        }

        private void OnObjectsStored(long startedAt)
        {
            try
            {
                m_sender?.PrimsStored(startedAt);
            }
            catch (Exception e)
            {
                m_log.DebugFormat("[MAPNOTICE] A store was not noted ({0})", e.GetType().Name);
            }
        }

        private void OnRegionOnline()
        {
            try
            {
                m_sender?.Start();
            }
            catch (Exception e)
            {
                m_log.DebugFormat("[MAPNOTICE] The start was not noted ({0})", e.GetType().Name);
            }
        }
    }
}
