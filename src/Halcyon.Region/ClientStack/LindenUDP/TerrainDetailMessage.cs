// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using LibreMetaverse;

namespace Halcyon.Region.ClientStack.LindenUDP
{
    /// <summary>
    /// The parse of the estate tools' <c>texturedetail</c> message (handoff brief 61 stage T2, ADR 0043 point 3; <c>LLPanelRegionTerrainInfo::sendUpdate</c> writes it): each parameter is the text
    /// <c>"slot id"</c>. The old parser used <c>Convert.ToInt16</c> and <c>new UUID(string)</c>, which throw on garbage on the packet thread; this one never throws. A parameter that is not a slot
    /// (an integer 0 to 3) and an id that parses is dropped, a null id is ignored, and a message of more than <see cref="MaxEntries"/> parameters is refused whole before any is looked at.
    /// </summary>
    public static class TerrainDetailMessage
    {
        /// <summary>A message has a slot for each of the four terrain textures and no more.</summary>
        public const int MaxEntries = 4;

        /// <summary>The longest parameter that can be an entry: a slot, a space and a UUID with its dashes (38 characters); longer is garbage and is not parsed.</summary>
        private const int MaxParameterBytes = 64;   // with the null terminator a viewer adds

        /// <summary>
        /// The entries of a message, in order. False, with no entries, when the message has more than <see cref="MaxEntries"/> parameters. Otherwise true and the entries are those that parsed: garbage and
        /// null ids are left out.
        /// </summary>
        public static bool TryParse(IReadOnlyList<byte[]> parameters, out List<KeyValuePair<int, UUID>> entries)
        {
            entries = new List<KeyValuePair<int, UUID>>();
            if (parameters == null)
                return true;
            if (parameters.Count > MaxEntries)
                return false;

            foreach (byte[] parameter in parameters)
            {
                if (parameter == null || parameter.Length == 0 || parameter.Length > MaxParameterBytes)
                    continue;

                string text = Utils.BytesToString(parameter);   // a viewer sends each parameter null-terminated; the old parser read it the same way
                string[] fields = text.Split(' ');
                if (fields.Length != 2)
                    continue;
                if (!int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out int slot) || slot < 0 || slot >= MaxEntries)
                    continue;
                if (!UUID.TryParse(fields[1], out UUID id) || id == UUID.Zero)
                    continue;

                entries.Add(new KeyValuePair<int, UUID>(slot, id));
            }
            return true;
        }
    }
}
