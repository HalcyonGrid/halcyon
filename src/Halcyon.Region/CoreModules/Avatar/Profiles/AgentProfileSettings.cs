// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using Halcyon.Configuration;

namespace Halcyon.Region.CoreModules.Avatar.Profiles
{
    /// <summary>
    /// The limits on the <c>AgentProfile</c> and <c>UploadAgentProfileImage</c> capabilities (handoff brief 20 item 2, <c>docs/profiles.md</c>), read from <c>[AgentProfile]</c>. Every key is optional.
    /// </summary>
    public sealed class AgentProfileSettings
    {
        /// <summary>The section the settings are read from.</summary>
        public const string Section = "AgentProfile";

        /// <summary>
        /// Whether the region offers the two capabilities. Off, a viewer uses the UDP profile messages and the generic messages for picks, notes and classifieds, as every viewer did before them
        /// (the viewers fall back when the capability is missing: <c>LLPanelProfileSecondLife::updateData</c>).
        /// </summary>
        public bool Enabled { get; private set; } = true;

        /// <summary>The largest profile picture upload, in bytes of JPEG 2000 (the viewer sends at most 256 by 256 pixels, which is a few tens of kilobytes). 16 KiB to 4 MiB.</summary>
        public int MaxImageBytes { get; private set; } = 512 * 1024;

        /// <summary>The longest side of a profile picture, in pixels. The viewer sends at most 256 (<c>LLProfileImagePicker::notify</c>, <c>MAX_DIM</c>); the default leaves room for a smaller grid's own viewer. 64 to 2048.</summary>
        public int MaxImageDimension { get; private set; } = 512;

        /// <summary>How many picture decodes may run at once in the process (decoding is CPU-bound, and the check decodes untrusted bytes), 1 to 16. A decode that cannot get a slot within a second is answered 503.</summary>
        public int MaxConcurrentImageDecodes { get; private set; } = 2;

        /// <summary>
        /// The most bytes (UTF-8) of a private note, 64 to 65530 (the column's and the viewer's own limit, <c>max_length</c> of <c>notes_edit</c> in <c>panel_profile_notes.xml</c>: Documented). The default is Halcyon's choice, not
        /// the viewer's: a note is a reminder, and 65,530 bytes at the write rate would be gigabytes a day per account.
        /// </summary>
        public int NotesMaxBytes { get; private set; } = 4096;

        /// <summary>The most notes one agent may keep (rows of <c>usernotes</c> with that owner), 1 to 100000. A note for a new avatar over this is refused (409); changing or deleting one never is.</summary>
        public int MaxNotesPerAgent { get; private set; } = 1000;

        /// <summary>Profiles one agent may read in a minute, 1 to 6000, then <c>429</c>. The viewer reads one for each profile it opens, and one for each avatar in the radar of some viewers.</summary>
        public int ReadsPerMinute { get; private set; } = 120;

        /// <summary>Profile changes (<c>PUT</c>) one agent may make in a minute, 1 to 600.</summary>
        public int WritesPerMinute { get; private set; } = 30;

        /// <summary>Profile picture uploads (tickets for one) one agent may ask for in an hour, 1 to 600: every upload is a new asset that is kept for ever.</summary>
        public int ImageUploadsPerHour { get; private set; } = 20;

        public static AgentProfileSettings FromConfig(IConfigSource source)
        {
            AgentProfileSettings settings = new AgentProfileSettings();
            IConfig config = source == null ? null : source.Configs[Section];
            if (config == null)
                return settings;

            settings.Enabled = config.GetBoolean("Enabled", settings.Enabled);
            settings.MaxImageBytes = Clamp(config.GetInt("MaxImageBytes", settings.MaxImageBytes), 16 * 1024, 4 * 1024 * 1024);
            settings.MaxImageDimension = Clamp(config.GetInt("MaxImageDimension", settings.MaxImageDimension), 64, 2048);
            settings.MaxConcurrentImageDecodes = Clamp(config.GetInt("MaxConcurrentImageDecodes", settings.MaxConcurrentImageDecodes), 1, 16);
            settings.NotesMaxBytes = Clamp(config.GetInt("NotesMaxBytes", settings.NotesMaxBytes), 64, AvatarProfileRules.MaxNotesBytes);
            settings.MaxNotesPerAgent = Clamp(config.GetInt("MaxNotesPerAgent", settings.MaxNotesPerAgent), 1, 100000);
            settings.ReadsPerMinute = Clamp(config.GetInt("ReadsPerMinute", settings.ReadsPerMinute), 1, 6000);
            settings.WritesPerMinute = Clamp(config.GetInt("WritesPerMinute", settings.WritesPerMinute), 1, 600);
            settings.ImageUploadsPerHour = Clamp(config.GetInt("ImageUploadsPerHour", settings.ImageUploadsPerHour), 1, 600);
            return settings;
        }

        private static int Clamp(int value, int min, int max)
        {
            return Math.Max(min, Math.Min(max, value));
        }
    }
}
