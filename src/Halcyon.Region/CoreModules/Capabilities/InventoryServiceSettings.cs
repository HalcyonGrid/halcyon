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
using Halcyon.Configuration;

namespace Halcyon.Region.CoreModules.Capabilities
{
    /// <summary>
    /// A region's <c>[InventoryService]</c> section: <c>public_url</c> (what viewers are given), <c>control_url</c> (one URL:
    /// a copy's internal port or a balancer's, ADR 0034) and <c>token</c>. <c>control_urls</c>, the list of every copy, was
    /// never released and is gone; it is not read under another name, and a region that still sets it is told what to do.
    /// </summary>
    public sealed class InventoryServiceSettings
    {
        public const string Section = "InventoryService";

        public string PublicUrl { get; private set; }
        public string ControlUrl { get; private set; }
        public string Token { get; private set; }

        /// <summary>Null when the section is complete; otherwise the one warning the region logs, and the region offers no inventory capabilities.</summary>
        public string Problem { get; private set; }

        /// <summary>True when the removed <c>control_urls</c> key is set: the module logs the problem at Error level.</summary>
        public bool OldKeyUsed { get; private set; }

        /// <summary>A usable configuration the region should still say something about (logged once at Warn), or null.</summary>
        public string Warning { get; private set; }

        public static InventoryServiceSettings Read(IConfigSource source)
        {
            IConfig config = source.Configs[Section];
            string publicUrl = (config?.GetString("public_url", String.Empty) ?? String.Empty).Trim();
            string controlUrl = (config?.GetString("control_url", String.Empty) ?? String.Empty).Trim();
            string token = config?.GetString("token", String.Empty) ?? String.Empty;
            bool oldKey = !String.IsNullOrWhiteSpace(config?.GetString("control_urls", String.Empty));

            InventoryServiceSettings settings = new InventoryServiceSettings { OldKeyUsed = oldKey };
            if (publicUrl.Length == 0 || controlUrl.Length == 0 || token.Length == 0)
            {
                settings.Problem = "[InventoryService] public_url, control_url and token are not all set." +
                    (oldKey ? " [InventoryService] control_urls is removed and no longer read: set [InventoryService] control_url to one URL, a copy's internal port or a balancer's (docs/inventory/scaling.md)." : "") +
                    " This region offers no inventory capabilities, and the UDP inventory fetch is retired: no viewer can read its inventory here, and Firestorm 7 cannot create folders. The inventory " +
                    "service is required; see docs/inventory/api.md.";
                return settings;
            }

            if (!Uri.TryCreate(controlUrl, UriKind.Absolute, out Uri uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                settings.Problem = "[InventoryService] control_url must be an http:// or https:// address, for example http://10.0.0.5:8005. This region offers no inventory capabilities.";
                return settings;
            }

            // Nothing of the value is quoted: user information can be a password, and the token travels in the path of every call.
            if (uri.UserInfo.Length > 0 || controlUrl.Contains('@') || uri.Query.Length > 0 || controlUrl.Contains('?') || uri.Fragment.Length > 0 || controlUrl.Contains('#'))
            {
                settings.Problem = "[InventoryService] control_url must be a plain address (a scheme, a host, a port and optionally a path prefix): no credentials, no query and no fragment. This region offers no inventory capabilities.";
                return settings;
            }

            if (uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback)
                settings.Warning = "[InventoryService] control_url is plain http to a host that is not this machine: the token travels in the path of every control call and the agents' secure session ids in ADDCAP. Use https, or keep the control port on a private network (docs/inventory/scaling.md).";

            settings.PublicUrl = publicUrl.TrimEnd('/');
            settings.ControlUrl = controlUrl.TrimEnd('/');
            settings.Token = token;
            return settings;
        }
    }
}
