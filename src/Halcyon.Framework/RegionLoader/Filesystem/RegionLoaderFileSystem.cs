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
using System.Collections.Generic;
using System.IO;
using Halcyon.Configuration;

namespace Halcyon.Framework.RegionLoader.Filesystem
{
    public class RegionLoaderFileSystem : IRegionLoader
    {
        private IConfigSource m_configSource;

        public void SetIniConfigSource(IConfigSource configSource)
        {
            m_configSource = configSource;
        }

        public RegionInfo[] LoadRegions()
        {
            string regionConfigPath = Path.Combine(Util.configDir(), "Regions");

            try
            {
                IConfig startupConfig = (IConfig)m_configSource.Configs["Startup"];
                regionConfigPath = startupConfig.GetString("regionload_regionsdir", regionConfigPath).Trim();
            }
            catch (Exception)
            {
                // No INI setting recorded.
            }

            if (!Directory.Exists(regionConfigPath))
            {
                Directory.CreateDirectory(regionConfigPath);
            }

            string[] configFiles = FindRegionFiles(regionConfigPath);

            if (configFiles.Length == 0)
            {
                new RegionInfo("DEFAULT REGION CONFIG", Path.Combine(regionConfigPath, "default.toml"), false, m_configSource);
                configFiles = FindRegionFiles(regionConfigPath);
            }

            RegionInfo[] regionInfos = new RegionInfo[configFiles.Length];
            for (int i = 0; i < configFiles.Length; i++)
            {
                RegionInfo regionInfo = new RegionInfo("REGION CONFIG #" + (i + 1), configFiles[i], false, m_configSource);
                regionInfos[i] = regionInfo;
            }

            return regionInfos;
        }

        /// <summary>
        /// The region definitions in a folder: every <c>*.toml</c>, and the <c>*.xml</c> of the older form that has no
        /// <c>.toml</c> of the same name. The XML form stays readable (the website toolkit writes it), with no end date.
        /// </summary>
        private static string[] FindRegionFiles(string regionConfigPath)
        {
            List<string> files = new List<string>(Directory.GetFiles(regionConfigPath, "*.toml"));
            foreach (string xmlFile in Directory.GetFiles(regionConfigPath, "*.xml"))
            {
                if (!File.Exists(Path.ChangeExtension(xmlFile, ".toml")))
                    files.Add(xmlFile);
            }
            files.Sort(StringComparer.Ordinal);
            return files.ToArray();
        }
    }
}
