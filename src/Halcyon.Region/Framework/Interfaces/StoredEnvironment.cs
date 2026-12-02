// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using LibreMetaverse;

namespace Halcyon.Region.Framework.Interfaces
{
    /// <summary>
    /// An extended (EEP) environment as the region database holds it: a region's (the row of <c>region_environment</c>) or a parcel's (the row of
    /// <c>parcel_environment</c>), database region upgrade 2. The day cycle is the settings LLSD of a day cycle, with its sky and water frames inline, as LLSD
    /// notation; <c>null</c> means "none of its own" (the shipped default day cycle for a region, the region's environment for a parcel).
    /// </summary>
    public sealed class StoredEnvironment
    {
        /// <summary>Rows written by a viewer through the ExtEnvironment capability.</summary>
        public const byte SourceViewer = 1;

        /// <summary>The row made once from the region's legacy Windlight settings (<c>regionenvironment</c>).</summary>
        public const byte SourceConvertedWindlight = 2;

        public UUID RegionId;

        /// <summary>The parcel's land UUID (<c>land.UUID</c>), or <see cref="UUID.Zero"/> for a region's own row.</summary>
        public UUID ParcelId;

        /// <summary>Rises with every change and never falls: viewers compare it with the one they hold to know a parcel's environment changed.</summary>
        public int Version = 1;

        public string DayCycle;
        public UUID DayAssetId = UUID.Zero;
        public string DayName = string.Empty;
        public int DayLength = 14400;
        public int DayOffset = 57600;

        /// <summary>Where the sky tracks 2, 3 and 4 start (a region's only); the ground-level track runs from 0 to the first.</summary>
        public double[] Altitudes = new double[] { 1000, 2000, 3000 };

        public uint Flags;

        /// <summary>
        /// What scripts set with <c>llSetEnvironment</c>, layered on the day cycle when it is shown (LLSD notation, <c>script_overrides</c> of database region upgrade 3); <c>null</c> when there is none.
        /// A change a viewer makes to the day cycle removes it.
        /// </summary>
        public string ScriptOverrides;

        /// <summary>A region's only: may a parcel's owner give the parcel an environment of its own.</summary>
        public bool AllowParcelOverride = true;

        public byte Source = SourceViewer;

        public StoredEnvironment Clone()
        {
            StoredEnvironment copy = (StoredEnvironment)MemberwiseClone();
            copy.Altitudes = (double[])Altitudes.Clone();
            return copy;
        }
    }
}
