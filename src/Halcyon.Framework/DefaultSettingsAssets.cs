// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using LibreMetaverse;

namespace Halcyon.Framework
{
    /// <summary>
    /// The ids of Halcyon's default sky, water and day cycle, the settings assets a new settings item names (handoff brief 16, docs/environment.md). The assets themselves are made by
    /// <c>DefaultEnvironments</c> in the region project and shipped in <c>bin/assets/EnvironmentAssetSet</c>; a test there fails if these ids and that code's ever differ. The ids never change once
    /// shipped. The inventory service, which cannot see the region project, creates a settings item with them.
    /// </summary>
    public static class DefaultSettingsAssets
    {
        public static readonly UUID Sky = new UUID("7b3a4999-6a36-5378-879c-a5bf2557841f");
        public static readonly UUID Water = new UUID("bba468d9-d840-557b-825f-eba336ecb704");
        public static readonly UUID DayCycle = new UUID("513448de-c4fb-55a6-8207-0588766a03f2");

        /// <summary>The default asset of a settings item's sub type (0 sky, 1 water, 2 day cycle, the low byte of the item's flags), or <see cref="UUID.Zero"/> for a sub type that does not exist.</summary>
        public static UUID ForSubType(int subType)
        {
            switch (subType)
            {
                case 0: return Sky;
                case 1: return Water;
                case 2: return DayCycle;
                default: return UUID.Zero;
            }
        }
    }
}
