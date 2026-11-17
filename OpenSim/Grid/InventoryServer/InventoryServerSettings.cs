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
using System.Collections.Generic;
using Halcyon.Configuration;

namespace Halcyon.InventoryServer
{
    /// <summary>
    /// What <c>inventoryserver.toml</c> says (ADR inventory/0002 points 1, 5 and 7), read through Halcyon.Configuration
    /// (ADR 0016), so <c>HALCYON__INVENTORYSERVER__TOKEN</c> and the other environment variables override the file.
    /// </summary>
    public sealed class InventoryServerSettings
    {
        public const string Section = "InventoryServer";
        public const string LibrarySection = "Library";

        public const int DefaultViewerPort = 8004;
        public const int DefaultInternalPort = 8005;
        public const int DefaultLeaseSeconds = 180;
        public const int DefaultAisMaxObjects = 20000;
        public const int DefaultShutdownDrainSeconds = 0;
        public const int DefaultRegistrationCacheSeconds = 5;

        /// <summary>The longest <c>registration_cache_seconds</c> allowed: it is the bound on how long a removal made through another copy goes unseen.</summary>
        public const int MaxRegistrationCacheSeconds = 30;

        /// <summary>An IP address or host name to listen on, or "*" for every address.</summary>
        public string ListenAddress { get; set; } = "*";

        /// <summary>The port viewers reach: capability URLs only. The one port an operator publishes.</summary>
        public int ViewerPort { get; set; } = DefaultViewerPort;

        /// <summary>The port the regions reach: the control routes and the health endpoints. Never published.</summary>
        public int InternalPort { get; set; } = DefaultInternalPort;

        /// <summary>The token the regions send with every control call; the same as each region's <c>[InventoryService] token</c>.</summary>
        public string Token { get; set; } = String.Empty;

        /// <summary>How long a registration lives after its last ADDCAP.</summary>
        public TimeSpan Lease { get; set; } = TimeSpan.FromSeconds(DefaultLeaseSeconds);

        /// <summary>
        /// How long the process keeps serving after SIGTERM or SIGINT, with /health/ready already answering 503, before it stops
        /// its listeners. A balancer that polls readiness every few seconds needs that long to stop sending requests to a copy
        /// that is going away (ADR 0032 point 6). Zero, the default, stops at once: right for one copy and for a proxy that
        /// retries a refused connection on another copy.
        /// </summary>
        public TimeSpan ShutdownDrain { get; set; } = TimeSpan.FromSeconds(DefaultShutdownDrainSeconds);

        /// <summary>
        /// How long a copy keeps a registration it read from the shared store before it reads it again (local monotonic time): the
        /// bound on how long a removal made through another copy is not seen. Zero turns the cache off.
        /// </summary>
        public TimeSpan RegistrationCache { get; set; } = TimeSpan.FromSeconds(DefaultRegistrationCacheSeconds);

        /// <summary>The MySQL connection string of the inventory database (the core database, unless inventory has its own).</summary>
        public string InventoryConnectionString { get; set; } = String.Empty;

        /// <summary>
        /// The MySQL connection string of the core database, where the regions store each avatar's attachments and the groups'
        /// membership: the inventory service reads <c>avatarattachments</c> to refuse a permission change on a worn item and
        /// <c>osgroupmembership</c> to check an item's group. Empty means the inventory connection string.
        /// </summary>
        public string CoreConnectionString { get; set; } = String.Empty;

        /// <summary>The most folders, items and links one AISv3 fetch answers; more is 403, and the viewer asks again with less depth.</summary>
        public int AisMaxObjects { get; set; } = DefaultAisMaxObjects;

        /// <summary>The core database's connection string, or the inventory one when it is not set.</summary>
        public string EffectiveCoreConnectionString
        {
            get { return String.IsNullOrWhiteSpace(CoreConnectionString) ? InventoryConnectionString : CoreConnectionString; }
        }

        /// <summary>The library description, relative to the working directory, as the simulator and the user server read it.</summary>
        public string LibrariesXmlFile { get; set; } = "./inventory/Libraries.xml";

        /// <summary>The library folder's name; "Library", as the simulator's sample has it (other values confuse viewers' translations).</summary>
        public string LibraryName { get; set; } = "Library";

        public static InventoryServerSettings FromConfig(IConfigSource source)
        {
            InventoryServerSettings settings = new InventoryServerSettings();

            IConfig server = source.Configs[Section];
            if (server != null)
            {
                settings.ListenAddress = server.GetString("listen_address", settings.ListenAddress);
                settings.ViewerPort = server.GetInt("viewer_port", settings.ViewerPort);
                settings.InternalPort = server.GetInt("internal_port", settings.InternalPort);
                settings.Token = server.GetString("token", settings.Token);
                settings.Lease = TimeSpan.FromSeconds(server.GetInt("lease_seconds", DefaultLeaseSeconds));
                settings.InventoryConnectionString = server.GetString("inventory_connection_string", settings.InventoryConnectionString);
                settings.CoreConnectionString = server.GetString("core_connection_string", settings.CoreConnectionString);
                settings.AisMaxObjects = server.GetInt("ais_max_objects", settings.AisMaxObjects);
                settings.ShutdownDrain = TimeSpan.FromSeconds(server.GetInt("shutdown_drain_seconds", DefaultShutdownDrainSeconds));
                settings.RegistrationCache = TimeSpan.FromSeconds(server.GetInt("registration_cache_seconds", DefaultRegistrationCacheSeconds));
            }

            IConfig library = source.Configs[LibrarySection];
            if (library != null)
            {
                settings.LibrariesXmlFile = library.GetString("LibrariesXMLFile", settings.LibrariesXmlFile);
                settings.LibraryName = library.GetString("LibraryName", settings.LibraryName);
            }

            return settings;
        }

        /// <summary>What stops the service starting, as sentences for the log. Empty when it can start.</summary>
        public IEnumerable<string> Problems()
        {
            if (String.IsNullOrWhiteSpace(Token))
                yield return "[InventoryServer] token is not set. Every region's [InventoryService] token must match it (or set HALCYON__INVENTORYSERVER__TOKEN).";
            if (String.IsNullOrWhiteSpace(InventoryConnectionString))
                yield return "[InventoryServer] inventory_connection_string is not set (or set HALCYON__INVENTORYSERVER__INVENTORY_CONNECTION_STRING).";
            if (ViewerPort < 0 || ViewerPort > 65535)
                yield return "[InventoryServer] viewer_port " + ViewerPort + " is not a port.";
            if (InternalPort < 0 || InternalPort > 65535)
                yield return "[InventoryServer] internal_port " + InternalPort + " is not a port.";
            if (ViewerPort == InternalPort && ViewerPort != 0)
                yield return "[InventoryServer] viewer_port and internal_port are both " + ViewerPort + ": the control routes must not be on the port viewers reach.";
            if (AisMaxObjects < 1)
                yield return "[InventoryServer] ais_max_objects must be at least 1.";
            if (Lease <= TimeSpan.Zero)
                yield return "[InventoryServer] lease_seconds must be more than 0.";
            else if (Lease > Halcyon.SharedStore.SharedKeys.MaxTtl)
                yield return "[InventoryServer] lease_seconds is the lifetime of a key in the shared store, which holds at most "
                    + Halcyon.SharedStore.SharedKeys.MaxTtl.TotalDays + " days.";
            if (ShutdownDrain < TimeSpan.Zero)
                yield return "[InventoryServer] shutdown_drain_seconds must not be negative.";
            if (RegistrationCache < TimeSpan.Zero || RegistrationCache > TimeSpan.FromSeconds(MaxRegistrationCacheSeconds))
                yield return "[InventoryServer] registration_cache_seconds must be from 0 (no cache) to " + MaxRegistrationCacheSeconds
                    + ": it is how long a removal made through another copy of the service can go unseen.";
        }
    }
}
