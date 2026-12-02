// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using Halcyon.Configuration;

namespace Halcyon.Region.CoreModules.Avatar.DisplayNames
{
    /// <summary>
    /// The display name rules of a grid (handoff brief 20 item 1, <c>docs/display-names.md</c>), read from <c>[DisplayNames]</c>. Every key is optional.
    /// </summary>
    public sealed class DisplayNameSettings
    {
        /// <summary>The section the settings are read from.</summary>
        public const string Section = "DisplayNames";

        /// <summary>
        /// The most characters a display name may have: the viewer's own limit (<c>LLFloaterDisplayName::onSave</c>, 31 code points), so a larger number would never be reached by an honest viewer.
        /// </summary>
        public const int ViewerMaxLength = 31;

        /// <summary>
        /// Whether the grid has display names. Off, neither capability is offered, which is how the viewer learns it (<c>LLAppViewer::updateNameLookupUrl</c> leaves the name cache without a lookup
        /// address, and the name-change dialog answers "could not set"): every name is the legacy name.
        /// </summary>
        public bool Enabled { get; private set; } = true;

        /// <summary>
        /// Days a resident must wait between two changes of display name, 0 to 364 (0: no wait). Second Life: 7 (Recalled: the wiki's page "Setting your display name" and the viewer's lock-out
        /// text, which says "several days"; the viewer itself only knows the date it is given). A reset to the legacy name does not wait and does not start a wait.
        /// </summary>
        public int ChangeIntervalDays { get; private set; } = 7;

        /// <summary>The most characters (Unicode code points) in a display name, 1 to 31.</summary>
        public int MaxLength { get; private set; } = ViewerMaxLength;

        /// <summary>
        /// How long a viewer may keep a name it was told, sent as <c>Cache-Control: max-age</c> (<c>LLAvatarNameCache::nameExpirationFromHeaders</c>; without it the viewer keeps a name an hour). A viewer in
        /// another region hears of a change only when the name it holds expires, so this is the longest a name can be wrong there. 60 to 86400.
        /// </summary>
        public int CacheSeconds { get; private set; } = 600;

        /// <summary>The most agent ids one <c>GetDisplayNames</c> request may ask about (the viewer sends at most about 90 in a request); more is refused whole. 1 to 200.</summary>
        public int MaxIdsPerLookup { get; private set; } = 100;

        /// <summary><c>GetDisplayNames</c> requests one agent may make in a minute, 1 to 6000. The viewer asks about every new face, in batches 0.1 s apart at the fastest.</summary>
        public int LookupsPerMinute { get; private set; } = 120;

        /// <summary><c>SetDisplayName</c> requests one agent may make in a minute, 1 to 600, whether or not they were accepted.</summary>
        public int ChangeRequestsPerMinute { get; private set; } = 6;

        public static DisplayNameSettings FromConfig(IConfigSource source)
        {
            DisplayNameSettings settings = new DisplayNameSettings();
            IConfig config = source == null ? null : source.Configs[Section];
            if (config == null)
                return settings;

            settings.Enabled = config.GetBoolean("Enabled", settings.Enabled);
            settings.ChangeIntervalDays = Clamp(config.GetInt("ChangeIntervalDays", settings.ChangeIntervalDays), 0, 364);
            settings.MaxLength = Clamp(config.GetInt("MaxLength", settings.MaxLength), 1, ViewerMaxLength);
            settings.CacheSeconds = Clamp(config.GetInt("CacheSeconds", settings.CacheSeconds), 60, 86400);
            settings.MaxIdsPerLookup = Clamp(config.GetInt("MaxIdsPerLookup", settings.MaxIdsPerLookup), 1, 200);
            settings.LookupsPerMinute = Clamp(config.GetInt("LookupsPerMinute", settings.LookupsPerMinute), 1, 6000);
            settings.ChangeRequestsPerMinute = Clamp(config.GetInt("ChangeRequestsPerMinute", settings.ChangeRequestsPerMinute), 1, 600);
            return settings;
        }

        private static int Clamp(int value, int min, int max)
        {
            return Math.Max(min, Math.Min(max, value));
        }
    }
}
