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
    /// Builds the working directory a test simulator runs in: the run-time data, a Halcyon.toml
    /// made from the sample for the test databases, and one region.
    /// </summary>
    public static class SimulatorRunDirectory
    {
        /// <param name="assetServerUrl">A whip:// URL, or null for assets on local disk.</param>
        /// <param name="regionId">The region's id, so a test can look it up afterwards.</param>
        /// <param name="grid">The grid servers to register with. Required: the simulator runs only as a grid region (ADR 0040).</param>
        /// <param name="environment">When not null, the database connection strings are left out of the file and put
        /// here as HALCYON__SECTION__KEY variables for the caller to give the process, the way a container is run.</param>
        /// <param name="configure">Last changes to the configuration before it is written, or null.</param>
        public static string Create(int httpPort, int regionPort, string assetServerUrl, GridEndpoints grid, Guid regionId,
            IDictionary<string, string> environment = null, Action<ConfigSource> configure = null,
            int regionX = 1000, int regionY = 1000, string regionName = "Integration Test Region")
        {
            if (grid == null)
                throw new ArgumentNullException(nameof(grid), "The simulator runs only as a grid region (ADR 0040): give the grid servers it registers with.");

            string repository = HalcyonDatabase.RepositoryRoot;

            string runDirectory = Path.Combine(Path.GetTempPath(), "halcyon-boot-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(runDirectory);

            // Run-time data the simulator reads from its working directory. The default asset
            // set (bin/assets) is left out on purpose: loading it is slow and not what is
            // being tested.
            CopyDirectory(Path.Combine(repository, "bin", "inventory"), Path.Combine(runDirectory, "inventory"));
            CopyDirectory(Path.Combine(repository, "bin", "data"), Path.Combine(runDirectory, "data"));

            // The configuration the operator would have: the sample, edited, as Halcyon.toml.
            ConfigSource config = new TomlConfigSource(Path.Combine(repository, "bin", "Halcyon.sample.toml"));

            // Region data (prims, terrain, parcels) is in the region database; estates are in core.
            Secret(config, "Startup", "storage_connection_string", HalcyonDatabase.RegionConnectionString, environment);
            Secret(config, "Startup", "estate_connection_string", HalcyonDatabase.CoreConnectionString, environment);
            Secret(config, "Startup", "core_connection_string", HalcyonDatabase.CoreConnectionString, environment);
            Secret(config, "Startup", "rdb_connection_template", HalcyonDatabase.RegionConnectionString, environment);
            Secret(config, "StandAlone", "user_source", HalcyonDatabase.CoreConnectionString, environment);
            config.Configs["Network"].Set("http_listener_port", httpPort);

            if (assetServerUrl != null)
            {
                // No local storage: every asset read and write goes to the server.
                config.Configs["Network"].Set("asset_server_url", assetServerUrl);
            }
            else
            {
                config.Configs["Network"].Remove("asset_server_url");
                config.Configs["Assets"].Set("LocalStoragePath", "./assets-local");
            }

            foreach (IConfig section in config.Configs)
            {
                foreach (string key in section.GetKeys())
                {
                    string value = section.GetString(key);
                    if (value.Contains("192.168.147.100"))
                        section.Set(key, value.Replace("192.168.147.100", "127.0.0.1"));
                }
            }

            config.Configs["Startup"].Set("gridmode", true);
            IConfig network = config.Configs["Network"];
            network.Set("grid_server_url", "http://127.0.0.1:" + grid.GridServerPort);
            network.Set("grid_send_key", GridEndpoints.Key);
            network.Set("grid_recv_key", GridEndpoints.Key);
            network.Set("user_server_url", "http://127.0.0.1:" + grid.UserServerPort);
            network.Set("user_send_key", GridEndpoints.Key);
            network.Set("user_recv_key", GridEndpoints.Key);
            network.Set("messaging_server_url", "http://127.0.0.1:" + grid.MessagingServerPort);

            configure?.Invoke(config);

            TomlConfigSource.Write(config, Path.Combine(runDirectory, "Halcyon.toml"));

            // The region definition, in TOML.
            Directory.CreateDirectory(Path.Combine(runDirectory, "Regions"));
            ConfigSource region = new ConfigSource();
            IConfig definition = region.AddConfig("Region");
            definition.Set("sim_UUID", regionId.ToString());
            definition.Set("sim_name", regionName);
            definition.Set("sim_location_x", regionX.ToString());
            definition.Set("sim_location_y", regionY.ToString());
            definition.Set("internal_ip_address", "0.0.0.0");
            definition.Set("internal_ip_port", regionPort.ToString());
            definition.Set("allow_alternate_ports", "false");
            definition.Set("external_host_name", "127.0.0.1");
            definition.Set("master_avatar_uuid", "00000000-0000-0000-0000-000000000000");
            definition.Set("master_avatar_first", "Test");
            definition.Set("master_avatar_last", "Owner");
            definition.Set("master_avatar_pass", "test");
            definition.Set("lastmap_uuid", "00000000-0000-0000-0000-000000000000");
            definition.Set("lastmap_refresh", "0");
            definition.Set("nonphysical_prim_max", "256");
            definition.Set("physical_prim_max", "10");
            definition.Set("clamp_prim_size", "false");
            definition.Set("object_capacity", "0");
            definition.Set("region_product", "1");
            definition.Set("region_access", "0");
            definition.Set("outside_ip", "");
            TomlConfigSource.Write(region, Path.Combine(runDirectory, "Regions", "test.toml"));

            return runDirectory;
        }


        /// <summary>Sets a connection string in the file, or leaves it out and offers it as an environment variable.</summary>
        private static void Secret(ConfigSource config, string section, string key, string value, IDictionary<string, string> environment)
        {
            if (environment == null)
            {
                config.Configs[section].Set(key, value);
                return;
            }

            config.Configs[section].Remove(key);
            environment[EnvironmentConfigSource.VariableName(section, key)] = value;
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
