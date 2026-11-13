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
using System.IO;
using System.Text.RegularExpressions;

namespace Halcyon.IntegrationTests
{
    /// <summary>Where a grid-mode simulator finds the grid servers.</summary>
    public sealed class GridEndpoints
    {
        public const string Key = "12charKeyCod";

        public int UserServerPort;
        public int GridServerPort;
        public int MessagingServerPort;
    }

    /// <summary>
    /// Builds the working directory a test simulator runs in: the run-time data, a Halcyon.ini
    /// made from the sample for the test databases, and one region.
    /// </summary>
    public static class SimulatorRunDirectory
    {
        /// <param name="assetServerUrl">A whip:// URL, or null for assets on local disk.</param>
        /// <param name="regionId">The region's id, so a test can look it up afterwards.</param>
        /// <param name="grid">The grid servers to register with, or null for standalone.</param>
        public static string Create(int httpPort, int regionPort, string assetServerUrl, GridEndpoints grid, Guid regionId)
        {
            string repository = HalcyonDatabase.RepositoryRoot;

            string runDirectory = Path.Combine(Path.GetTempPath(), "halcyon-boot-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(runDirectory);

            // Run-time data the simulator reads from its working directory. The default asset
            // set (bin/assets) is left out on purpose: loading it is slow and not what is
            // being tested.
            CopyDirectory(Path.Combine(repository, "bin", "inventory"), Path.Combine(runDirectory, "inventory"));
            CopyDirectory(Path.Combine(repository, "bin", "data"), Path.Combine(runDirectory, "data"));

            string ini = File.ReadAllText(Path.Combine(repository, "bin", "Halcyon.sample.ini"));

            // Region data (prims, terrain, parcels) is in the region database; estates are in core.
            ini = SetKey(ini, "storage_connection_string", HalcyonDatabase.RegionConnectionString);
            ini = Regex.Replace(ini, @"^(\s*)(storage_connection_string\s*=.*)$",
                m => m.Groups[1].Value + m.Groups[2].Value + "\n" + m.Groups[1].Value + "estate_connection_string = \"" + HalcyonDatabase.CoreConnectionString + "\"",
                RegexOptions.Multiline);
            ini = SetKey(ini, "core_connection_string", HalcyonDatabase.CoreConnectionString);
            ini = SetKey(ini, "rdb_connection_template", HalcyonDatabase.RegionConnectionString);
            ini = SetKey(ini, "user_source", HalcyonDatabase.CoreConnectionString);
            ini = SetKey(ini, "http_listener_port", httpPort.ToString(), false);
            ini = Regex.Replace(ini, @"^(\s*)physics\s*=.*$", "$1physics = basicphysics", RegexOptions.Multiline);

            if (assetServerUrl != null)
            {
                // No local storage: every asset read and write goes to the server.
                ini = SetKey(ini, "asset_server_url", assetServerUrl);
            }
            else
            {
                ini = Regex.Replace(ini, @"^(\s*)asset_server_url\s*=.*$", "$1;asset_server_url not set: assets are local for this test", RegexOptions.Multiline);
                ini = ini.Replace(";LocalStoragePath = \"./assets-local\"", "LocalStoragePath = \"./assets-local\"");
            }

            ini = ini.Replace("192.168.147.100", "127.0.0.1");

            if (grid != null)
            {
                ini = Regex.Replace(ini, @"^(\s*);gridmode\s*=.*$", "$1gridmode = true", RegexOptions.Multiline);
                ini = SetKey(ini, "grid_server_url", "http://127.0.0.1:" + grid.GridServerPort);
                ini = SetKey(ini, "grid_send_key", GridEndpoints.Key);
                ini = SetKey(ini, "grid_recv_key", GridEndpoints.Key);
                ini = SetKey(ini, "user_server_url", "http://127.0.0.1:" + grid.UserServerPort);
                ini = SetKey(ini, "user_send_key", GridEndpoints.Key);
                ini = SetKey(ini, "user_recv_key", GridEndpoints.Key);
                ini = SetKey(ini, "messaging_server_url", "http://127.0.0.1:" + grid.MessagingServerPort);
            }

            File.WriteAllText(Path.Combine(runDirectory, "Halcyon.ini"), ini);

            Directory.CreateDirectory(Path.Combine(runDirectory, "Regions"));
            File.WriteAllText(Path.Combine(runDirectory, "Regions", "test.xml"),
                "<Root>\n  <Config\n" +
                "   sim_UUID=\"" + regionId + "\"\n" +
                "   sim_name=\"Integration Test Region\"\n" +
                "   sim_location_x=\"1000\"\n" +
                "   sim_location_y=\"1000\"\n" +
                "   internal_ip_address=\"0.0.0.0\"\n" +
                "   internal_ip_port=\"" + regionPort + "\"\n" +
                "   allow_alternate_ports=\"false\"\n" +
                "   external_host_name=\"127.0.0.1\"\n" +
                "   master_avatar_uuid=\"00000000-0000-0000-0000-000000000000\"\n" +
                "   master_avatar_first=\"Test\"\n" +
                "   master_avatar_last=\"Owner\"\n" +
                "   master_avatar_pass=\"test\"\n" +
                "   lastmap_uuid=\"00000000-0000-0000-0000-000000000000\"\n" +
                "   lastmap_refresh=\"0\"\n" +
                "   nonphysical_prim_max=\"256\"\n" +
                "   physical_prim_max=\"10\"\n" +
                "   clamp_prim_size=\"false\"\n" +
                "   object_capacity=\"0\"\n" +
                "   region_product=\"1\"\n" +
                "   region_access=\"0\"\n" +
                "   outside_ip=\"\"\n" +
                "  />\n</Root>\n");

            return runDirectory;
        }


        private static string SetKey(string ini, string key, string value, bool quote = true)
        {
            string replacement = quote ? key + " = \"" + value + "\"" : key + " = " + value;
            string result = Regex.Replace(ini, @"^(\s*)" + Regex.Escape(key) + @"\s*=.*$", m => m.Groups[1].Value + replacement, RegexOptions.Multiline);

            if (ReferenceEquals(result, ini) || result == ini)
                throw new InvalidOperationException("Setting '" + key + "' not found in the sample configuration");

            return result;
        }

        private static void CopyDirectory(string source, string destination)
        {
            if (!Directory.Exists(source))
                return;

            Directory.CreateDirectory(destination);

            foreach (string file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true);

            foreach (string directory in Directory.GetDirectories(source))
                CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }
}
