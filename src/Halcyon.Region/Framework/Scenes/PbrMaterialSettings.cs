// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using Halcyon.Configuration;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// The limits on PBR material changes (handoff brief 17 stage d, ADR 0042 point 5, <c>docs/pbr-materials.md</c> "Limits, and where they are set"), read from <c>[PbrMaterials]</c>.
    /// There is no <c>Enabled</c> switch (ADR 0042 option F, open question 4: the owner accepted none).
    /// </summary>
    public sealed class PbrMaterialSettings
    {
        /// <summary>The section the settings are read from.</summary>
        public const string Section = "PbrMaterials";

        /// <summary>The most entries one <c>ModifyMaterialParams</c> request may carry (the viewer's own <c>MAX_TASK_UPDATES</c>). More refuses the whole request.</summary>
        public int MaxUpdatesPerRequest { get; private set; } = 255;

        /// <summary>The most entries one agent may send in a minute, counted per entry. A request over it is refused (429) and nothing in it is applied.</summary>
        public int UpdatesPerAgentPerMinute { get; private set; } = 2000;

        /// <summary>The shortest time between two override messages for one prim, in milliseconds (read by stage 17e).</summary>
        public int UpdateIntervalMs { get; private set; } = 250;

        /// <summary>The most override messages one viewer is sent in one interval (read by stage 17e).</summary>
        public int MaxMessagesPerViewerPerInterval { get; private set; } = 32;

        public static PbrMaterialSettings FromConfig(IConfigSource source)
        {
            PbrMaterialSettings settings = new PbrMaterialSettings();
            IConfig config = source == null ? null : source.Configs[Section];
            if (config == null)
                return settings;

            settings.MaxUpdatesPerRequest = Clamp(config.GetInt("MaxUpdatesPerRequest", settings.MaxUpdatesPerRequest), 1, 255);
            settings.UpdatesPerAgentPerMinute = Clamp(config.GetInt("UpdatesPerAgentPerMinute", settings.UpdatesPerAgentPerMinute), 1, 1000000);
            settings.UpdateIntervalMs = Clamp(config.GetInt("UpdateIntervalMs", settings.UpdateIntervalMs), 10, 10000);
            settings.MaxMessagesPerViewerPerInterval = Clamp(config.GetInt("MaxMessagesPerViewerPerInterval", settings.MaxMessagesPerViewerPerInterval), 1, 1000);
            return settings;
        }

        private static int Clamp(int value, int min, int max)
        {
            return Math.Max(min, Math.Min(max, value));
        }
    }
}
