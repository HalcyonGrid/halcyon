using System;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using log4net;

namespace Halcyon.ApplicationPlugins.SeedRegion
{
    /// <summary>
    /// <c>[Startup] seed_land</c> (handoff brief 107, stage 2b): applies the land file to the region once, when its land is a new region's (<see cref="RegionLandSeeder"/>). It runs right after <c>seed_oar</c> (an archive carries no
    /// parcels) and, like it, before the admin API listens and before the process reports it has started. Off when the setting is not set. A failed seed is logged and the region carries on; the key set in a process with more than one region
    /// stops the process.
    /// </summary>
    public sealed class RegionLandSeedStartup : IStartupStep
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private HalcyonBase m_halcyon;

        public void Initialize(HalcyonBase halcyon)
        {
            m_halcyon = halcyon;
        }

        public void PostInitialize()
        {
            string file = RegionLandSeeder.FilePath(m_halcyon.ConfigSource.Source);
            if (file == null)
                return;

            Scene[] scenes = m_halcyon.SceneManager.Scenes.ToArray();
            string problem = RegionLandSeeder.Problem(m_halcyon.ConfigSource.Source, scenes.Length);
            if (problem != null)
            {
                m_log.FatalFormat("[SEED]: Halting startup: {0}", problem);
                Environment.Exit(1);
                return;
            }

            foreach (Scene scene in scenes)
                RegionLandSeeder.Seed(scene, file, Util.dataDir());
        }
    }
}
