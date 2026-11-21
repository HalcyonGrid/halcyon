// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using LibreMetaverse;

namespace Halcyon.Scripting
{
    /// <summary>
    /// The functions of the LSL gap check (docs/lsl-coverage.md) that read an object or an avatar of the region: <c>llGetInventoryDesc</c>, <c>llGetObjectLinkKey</c> and <c>llName2Key</c>. They change
    /// nothing, take no permission (the wiki lists none), and answer a key or a name that is nothing with an empty string or NULL_KEY; a key is read with <c>TryParse</c> and never cast.
    /// </summary>
    public partial class LSLSystemAPI
    {
        public string llGetInventoryDesc(string item)
        {
            lock (m_host.TaskInventory)
            {
                foreach (KeyValuePair<UUID, TaskInventoryItem> inv in m_host.TaskInventory)
                {
                    if (string.Equals(inv.Value.Name, item, StringComparison.Ordinal))
                        return inv.Value.Description ?? string.Empty;
                }
            }

            ScriptShoutError("llGetInventoryDesc: no item with that name");
            return string.Empty;
        }

        public string llGetObjectLinkKey(string object_id, int link)
        {
            string none = UUID.Zero.ToString();
            if (!UUID.TryParse(object_id, out UUID id) || id == UUID.Zero)
                return none;
            SceneObjectPart any = World.GetSceneObjectPart(id);
            SceneObjectGroup group = any?.ParentGroup;
            if (group == null)
                return none;

            // The numbers are the ones llGetLinkKey takes, counted in that object: 0 and 1 the root, 2 and up the children, then the seated avatars; LINK_THIS is the script's own prim and
            // so means something only in the script's own object.
            if (link == ScriptBaseClass.LINK_THIS)
                return ReferenceEquals(group, m_host.ParentGroup) ? m_host.UUID.ToString() : none;
            if (link < 0)
                return none;
            if (link <= 1)
                return group.RootPart.UUID.ToString();
            if (link <= group.PartCount)
            {
                SceneObjectPart part = group.GetLinkNumPart(link);
                return part == null ? none : part.UUID.ToString();
            }
            ScenePresence seated = group.GetSeatedAvatarByLink(link);
            return seated == null ? none : seated.UUID.ToString();
        }

        public string llName2Key(string name)
        {
            string wanted = name?.Trim();
            if (string.IsNullOrEmpty(wanted))
                return UUID.Zero.ToString();

            // Account names are stored composed (NFC): a script's decomposed spelling of the same name finds it (docs/unicode.md). Case is ignored by the comparison, accents are not.
            try
            {
                wanted = wanted.Normalize(System.Text.NormalizationForm.FormC);
            }
            catch (ArgumentException)
            {
                return UUID.Zero.ToString();   // a lone surrogate is no one's name
            }

            // An avatar that is in the region (a root agent): by "First Last", by "first.last" and by the user name, which is the first name alone for "Resident" (the forms the LSL name functions use).
            foreach (ScenePresence presence in World.GetAvatars())
            {
                if (presence.IsChildAgent)
                    continue;
                string first = presence.Firstname ?? string.Empty;
                string last = presence.Lastname ?? string.Empty;
                if (string.Equals(wanted, first + " " + last, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(wanted, first + "." + last, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(wanted, DisplayNameRules.UserName(first, last), StringComparison.OrdinalIgnoreCase)
                    || string.Equals(wanted, DisplayNameRules.LegacyName(first, last), StringComparison.OrdinalIgnoreCase))
                    return presence.UUID.ToString();
            }
            return UUID.Zero.ToString();
        }
    }
}
