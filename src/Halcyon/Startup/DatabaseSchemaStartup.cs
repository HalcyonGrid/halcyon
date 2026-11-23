using System;
using System.Collections.Generic;
using Halcyon.Data;
using Halcyon.Framework;

namespace Halcyon.ApplicationPlugins.DatabaseSchema
{
    /// <summary>
    /// The schema gate of the simulator (ADR 0047 point 8, handoff brief 65 R3): the first start-up step, before a module loads, a region is created or anything listens, reads
    /// <c>schema_version</c> once on each database the process opens and stops the process (exit code 1, one <c>Fatal</c> line that names the series, the level found and needed and the
    /// <c>hc-database --upgrade</c> command, never the connection string) when it is older than this build needs or was made by a newer major. A newer schema of this major is never refused: that is a rollback.
    /// A database that cannot be reached is one warning and the start goes on as it did before the gate. It is a start-up step and nothing else: no health probe reads the database (AGENTS.md rule 10),
    /// and a region brought online later in a running process opens no database of its own, so it is not checked again.
    /// </summary>
    public sealed class DatabaseSchemaStartup : IStartupStep
    {
        /// <summary>
        /// The databases a simulator opens: the core series through the core, inventory and estate connections (the estate tables are core's) and the rdb series through the region storage connection.
        /// A schema made with <c>--type both</c> is one database for several of them, and is read once.
        /// </summary>
        public static IEnumerable<SchemaTarget> Targets(ConfigSettings settings)
        {
            return new[]
            {
                SchemaTarget.Core(settings.CoreConnectionString ?? string.Empty),
                SchemaTarget.Core(settings.InventorySource ?? string.Empty),
                SchemaTarget.Core(settings.EstateConnectionString ?? string.Empty),
                SchemaTarget.Rdb(settings.StorageConnectionString ?? string.Empty),
            };
        }

        public void Initialize(HalcyonBase halcyon)
        {
            if (!SchemaGate.Passes("STARTUP", Targets(halcyon.ConfigurationSettings)))
                Environment.Exit(SchemaGate.ExitCode);
        }

        public void PostInitialize()
        {
        }
    }
}
