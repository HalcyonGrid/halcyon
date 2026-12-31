/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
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
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using Halcyon.Configuration;
using Halcyon.Data.Inventory.MySQL;
using Halcyon.SharedStore;
using log4net;
using log4net.Config;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Health;
using Halcyon.Framework.Metrics;

namespace Halcyon.InventoryServer
{
    /// <summary>
    /// The inventory service's executable (ADR inventory/0002). Reads <c>inventoryserver.toml</c> from
    /// <c>Util.configDir()</c> (or the file <c>-config</c> names), then <c>HALCYON__SECTION__KEY</c> variables and the command
    /// line over it (ADR 0016); listens on the viewer and internal ports; stops on SIGTERM or Ctrl-C (ADR 0028).
    /// </summary>
    public static class Program
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public const string ConfigFileName = "inventoryserver.toml";

        public static int Main(string[] args)
        {
            // The executable is its own container health probe; nothing else may run first (ADR 0028).
            if (HealthCheckCommand.IsRequested(args))
                return HealthCheckCommand.Run(args);

            // Before a request is sent: the runtime would keep memory for each one.
            HttpClientMetrics.TurnOff();

            XmlConfigurator.Configure(LogManager.GetRepository(Assembly.GetEntryAssembly()));
            m_log.InfoFormat("[INVENTORY SERVER]: Halcyon.InventoryServer {0} starting", Halcyon.VersionInfo.BuildVersion);

            ArgvConfigSource argv = new ArgvConfigSource(args);
            argv.AddSwitch("Startup", "config");
            string configPath = argv.Configs["Startup"].GetString("config", Path.Combine(Util.configDir(), ConfigFileName));

            ConfigSource config;
            try
            {
                config = ConfigFiles.Open(configPath);
                m_log.InfoFormat("[INVENTORY SERVER]: Read {0}", configPath);
            }
            catch (FileNotFoundException)
            {
                // Everything can come from the environment, as in a container whose secrets are not in a file.
                m_log.WarnFormat("[INVENTORY SERVER]: No {0}; using the defaults and the environment", configPath);
                config = new ConfigSource();
            }
            catch (ConfigException e)
            {
                m_log.FatalFormat("[INVENTORY SERVER]: {0} cannot be read: {1}", configPath, e.Message);
                return 1;
            }

            // The metrics receiver's token is a secret: the environment may set it, the file may not (ADR 0038).
            string headersInFile = MetricsSettings.FileProblem(config, configPath);
            if (headersInFile != null)
            {
                m_log.Fatal("[INVENTORY SERVER]: " + headersInFile);
                return 1;
            }

            config.Merge(new EnvironmentConfigSource());
            foreach (string name in EnvironmentConfigSource.NamesIn(Environment.GetEnvironmentVariables()))
                m_log.InfoFormat("[INVENTORY SERVER]: Configuration layer: environment variable {0}", name);
            config.Merge(argv);

            InventoryServerSettings settings = InventoryServerSettings.FromConfig(config);
            MetricsSettings metrics = MetricsSettings.FromConfig(config);
            string[] problems = settings.Problems().Concat(metrics.Problems()).ToArray();
            if (problems.Length > 0)
            {
                foreach (string problem in problems)
                    m_log.Fatal("[INVENTORY SERVER]: " + problem);
                return 1;
            }

            // The schema gate (ADR 0047 point 8): the inventory database and the core database (worn attachments, group membership; one database when no core string is set) are each read
            // once before anything is made or listens. Older than this build needs, or made by a newer major, is exit code 1 (this program's code for every reason the operator has to act).
            if (!Halcyon.Data.SchemaGate.Passes("INVENTORY SERVER", new[]
                {
                    Halcyon.Data.SchemaTarget.Core(settings.InventoryConnectionString ?? String.Empty),
                    Halcyon.Data.SchemaTarget.Core(settings.EffectiveCoreConnectionString ?? String.Empty),
                }))
                return Halcyon.Data.SchemaGate.ExitCode;

            // ADR 0038: off unless [Metrics] otlp_endpoint is set. Stopped after the drain and the listeners, so the last values are sent.
            IDisposable export = MetricsExport.Start(metrics, "halcyon-inventory", Halcyon.VersionInfo.Version);

            ICheckedInventoryStorage storage = new CheckedInventoryStorage(new MySqlInventoryStorage(settings.InventoryConnectionString));

            // Relative to the working directory, as the simulator and the user server read it: the same files give the
            // same folder and item IDs in all three (ADR inventory/0002 point 7).
            LibraryRootFolder library = new LibraryRootFolder(settings.LibrariesXmlFile, settings.LibraryName);

            WornAttachments worn = new WornAttachments(settings.EffectiveCoreConnectionString);

            // Group membership, for an item's group: read from the core database on every check that needs it, never cached, so
            // any copy answers any call and a member who leaves is refused at once. The core string must reach osgroupmembership.
            GroupMembership membership = new GroupMembership(settings.EffectiveCoreConnectionString);

            // The grid's shared store (ADR 0034) when [SharedStore] names one: every copy of this service then answers for every
            // registration. With none, this process keeps them itself, which is right for one copy only. A problem with the store
            // (a password in a file, a server that cannot be reached) is fatal with its message, which never holds the connection.
            SharedStoreConnection shared;
            try
            {
                shared = SharedStoreConnection.OpenFromConfig(config, SharedStoreFeatures.None, "halcyon-inventory");
            }
            catch (ConfigException e)
            {
                m_log.FatalFormat("[INVENTORY SERVER]: {0}", e.Message);
                MetricsExport.Stop(export);
                return 1;
            }

            IRegistrationStore registrations = shared != null ? new RespRegistrationStore(shared) : null;
            m_log.InfoFormat(shared != null
                ? "[INVENTORY SERVER]: Registrations: in the shared store at {0}; any copy answers any capability (cache {1} s)."
                : "[INVENTORY SERVER]: Registrations: in this process (no shared store); run one copy of the service. (cache {1} s)",
                shared?.Server, settings.RegistrationCache.TotalSeconds);

            try
            {
                using (ManualResetEventSlim stop = new ManualResetEventSlim(false))
                using (InventoryServer server = new InventoryServer(settings, storage, library, null, worn.WornItems, registrations, membership.IsMember,
                    new Halcyon.Data.MySQL.MySQLNotecardRecords(settings.InventoryConnectionString)))
                using (new ShutdownSignals(signal =>
                {
                    m_log.InfoFormat("[INVENTORY SERVER]: {0} received, stopping", signal);
                    server.Health.BeginShutdown();
                    stop.Set();
                }))
                {
                    try
                    {
                        server.Start();
                    }
                    catch (Exception e) when (e is IOException || e is SocketException || e is InvalidOperationException)
                    {
                        m_log.Fatal("[INVENTORY SERVER]: Could not listen on the viewer port " + settings.ViewerPort + " or the internal port " + settings.InternalPort, e);
                        return 2;
                    }

                    m_log.InfoFormat("[INVENTORY SERVER]: Viewers: {0}; regions and health: {1}",
                        String.Join(", ", server.ViewerAddresses), String.Join(", ", server.InternalAddresses));

                    stop.Wait();

                    // Readiness is already 503 (the signal handler turned it); a balancer needs a moment to notice, and until it
                    // does, requests it sends here are still answered (ADR 0032 point 6).
                    if (settings.ShutdownDrain > TimeSpan.Zero)
                    {
                        m_log.InfoFormat("[INVENTORY SERVER]: Draining for {0} s before the listeners stop", settings.ShutdownDrain.TotalSeconds);
                        Thread.Sleep(settings.ShutdownDrain);
                    }

                    server.Stop();
                }
            }
            finally
            {
                // After the drain and the listeners: nothing asks the store any more. The process owns the one connection.
                shared?.Dispose();
            }

            MetricsExport.Stop(export);
            return 0;
        }
    }
}
