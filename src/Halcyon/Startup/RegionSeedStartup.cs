using System;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using log4net;

namespace Halcyon.ApplicationPlugins.SeedRegion
{
    /// <summary>
    /// <c>[Startup] seed_oar</c> (handoff brief 32): loads the archive into the region once, when it is empty (<see cref="RegionSeeder"/>). It runs after the regions have been created and have loaded their
    /// objects from storage, and before the admin API listens and before the process reports it has started (the start-up latch is set when every step has finished), so nobody sees the region half way.
    /// Off when the setting is not set. A failed seed is logged and the region carries on; the key set in a process with more than one region stops the process.
    /// </summary>
    public sealed class RegionSeedStartup : IStartupStep
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private HalcyonBase m_halcyon;

        public void Initialize(HalcyonBase halcyon)
        {
            m_halcyon = halcyon;
        }

        public void PostInitialize()
        {
            string archive = RegionSeeder.ArchivePath(m_halcyon.ConfigSource.Source);
            if (archive == null)
                return;

            Scene[] scenes = m_halcyon.SceneManager.Scenes.ToArray();
            string problem = RegionSeeder.Problem(m_halcyon.ConfigSource.Source, scenes.Length);
            if (problem != null)
            {
                m_log.FatalFormat("[SEED]: Halting startup: {0}", problem);
                Environment.Exit(1);
                return;
            }

            // A process with no region (every definition disabled) has nothing to seed. A region brought online later by the admin API is not seeded: the seed is a start-up step.
            foreach (Scene scene in scenes)
                RegionSeeder.Seed(scene, archive, Util.dataDir());
        }
    }
}
