// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Halcyon.Region.CoreModules.World.MapNotices
{
    /// <summary>
    /// What a map service says it wants to be told, from its rules (<c>GET {base}/maprules/{region}</c>, docs/map-change-notices.md): the events in <c>info.pushNotifyEvents</c>
    /// (<c>ValidatedPrimDBUpdate</c> for prims, <c>TerrainUpdate</c> for terrain, <c>EnvironmentUpdate</c> for the environment, and <c>AnyDBUpdate</c>, which asks for prims and terrain) and the prim codes in
    /// <c>pCodesToIgnore</c>. The other rule fields are not read.
    /// </summary>
    public sealed class MapRules
    {
        private HashSet<uint> m_ignored = new HashSet<uint>();

        public bool WantsPrim { get; private set; }
        public bool WantsTerrain { get; private set; }

        /// <summary>The service advertises <c>EnvironmentUpdate</c>: it knows the <c>Environment</c> change. A service that does not answers 400 to it.</summary>
        public bool WantsEnvironment { get; private set; }

        public IReadOnlyCollection<uint> PCodesToIgnore { get { return m_ignored; } }

        /// <summary>The rules in the text, or null when it is not a rules document (no <c>info.pushNotifyEvents</c> array).</summary>
        public static MapRules Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;

            try
            {
                using (JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 }))
                {
                    JsonElement root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object
                        || !root.TryGetProperty("info", out JsonElement info) || info.ValueKind != JsonValueKind.Object
                        || !info.TryGetProperty("pushNotifyEvents", out JsonElement events) || events.ValueKind != JsonValueKind.Array)
                        return null;

                    MapRules rules = new MapRules();
                    foreach (JsonElement name in events.EnumerateArray())
                    {
                        if (name.ValueKind != JsonValueKind.String)
                            continue;
                        switch (name.GetString())
                        {
                            case "ValidatedPrimDBUpdate":
                                rules.WantsPrim = true;
                                break;
                            case "TerrainUpdate":
                                rules.WantsTerrain = true;
                                break;
                            case "EnvironmentUpdate":
                                rules.WantsEnvironment = true;
                                break;
                            case "AnyDBUpdate":
                                rules.WantsPrim = true;
                                rules.WantsTerrain = true;
                                break;
                        }
                    }

                    if (root.TryGetProperty("pCodesToIgnore", out JsonElement codes) && codes.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement code in codes.EnumerateArray())
                        {
                            if (code.ValueKind == JsonValueKind.Number && code.TryGetUInt32(out uint value))
                                rules.m_ignored.Add(value);
                        }
                    }

                    return rules;
                }
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>Whether the service does not want a change to a prim with this code (<c>pCodesToIgnore</c>). A change that is not one prim's (-1) is never ignored.</summary>
        public bool Ignores(int pcode)
        {
            return pcode >= 0 && m_ignored.Contains((uint)pcode);
        }
    }
}
