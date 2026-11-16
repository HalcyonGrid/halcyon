using System;
using System.IO;
using System.Reflection;

namespace Halcyon.Database
{
    /// <summary>Which Halcyon database to create.</summary>
    public enum SchemaKind
    {
        /// <summary>Users, inventory, the grid's regions, economy: what the grid servers and the simulator's core connection use.</summary>
        Core,

        /// <summary>Prims, terrain, parcels, estates: what a region server stores its regions in.</summary>
        Region,
    }

    /// <summary>The schema dumps, which are embedded in the tool from /database in the repository.</summary>
    public static class Schemas
    {
        public const string CoreDefaultName = "halcyon";
        public const string RegionDefaultName = "halcyon_rdb";

        public static string DefaultName(SchemaKind kind)
        {
            return kind == SchemaKind.Core ? CoreDefaultName : RegionDefaultName;
        }

        /// <summary>The name of the upgrade series of a schema kind: the folder of its scripts under database/upgrades.</summary>
        public static string SeriesName(SchemaKind kind)
        {
            return kind == SchemaKind.Core ? "core" : "rdb";
        }

        public static string ResourceName(SchemaKind kind)
        {
            return kind == SchemaKind.Core ? "halcyon-core-base.sql" : "halcyon-rdb-base.sql";
        }

        /// <summary>The SQL text of a schema dump.</summary>
        public static string Read(SchemaKind kind)
        {
            using (Stream stream = typeof(Schemas).Assembly.GetManifestResourceStream(ResourceName(kind)))
            {
                if (stream == null)
                    throw new InvalidOperationException("The schema " + ResourceName(kind) + " is not embedded in this build.");

                using (StreamReader reader = new StreamReader(stream))
                    return reader.ReadToEnd();
            }
        }
    }
}
