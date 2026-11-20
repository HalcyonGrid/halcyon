// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Text;
using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Avatar.Profiles
{
    /// <summary>
    /// What the two ways of writing and reading a profile have in common (handoff brief 20 item 2, <c>docs/profiles.md</c>): the UDP messages (<c>AvatarProperties*</c>, in
    /// <see cref="AvatarProfilesModule"/>) and the capability <c>AgentProfile</c> (<see cref="AgentProfileModule"/>) both clean a profile text, bound it and describe the account type through
    /// these, so that a profile reads the same whichever a viewer asked by.
    /// </summary>
    public static class AvatarProfileRules
    {
        /// <summary>
        /// The most bytes (UTF-8) of an about text, the second life one or the first life one: the viewer's own limit (<c>max_length</c> of <c>sl_description_edit</c> and
        /// <c>fl_description_edit</c>, 65000) and below what a MySQL <c>text</c> column holds (65535 bytes).
        /// </summary>
        public const int MaxAboutBytes = 65000;

        /// <summary>The most bytes (UTF-8) a private note can be given: the viewer's limit (<c>notes_edit</c>, 65530) and a <c>text</c> column's. What a region accepts is <c>[AgentProfile] NotesMaxBytes</c> (4096), never more than this.</summary>
        public const int MaxNotesBytes = 65530;

        /// <summary>
        /// Cleans the text of a profile or a note and checks its size. A profile text is written freely and keeps its newlines, tabs, its right-to-left marks (a language needs them) and emoji;
        /// what goes is what is not text, or hides or reorders it: the C0 and C1 control characters but the newline and the tab (a carriage return is dropped: a line ends with a newline),
        /// the bidirectional embedding, override and isolate characters (U+202A to U+202E, U+2066 to U+2069: they make one line read as another), unpaired surrogates and the two
        /// non-characters U+FFFE and U+FFFF. False, with nothing stored, when what is left is more than <paramref name="maxBytes"/> bytes of UTF-8: a text is refused and never cut, so that
        /// nobody keeps half of what they wrote.
        /// </summary>
        public static bool TryCleanText(string text, int maxBytes, out string clean)
        {
            clean = string.Empty;
            if (text == null)
                return true;

            // Far more characters than the bound allows bytes (what cleaning removes is a small part of any real text) is refused without being scanned.
            if (text.Length > (long)maxBytes * 4)
                return false;

            StringBuilder kept = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    kept.Append(c).Append(text[i + 1]);
                    i++;
                    continue;
                }

                if (char.IsSurrogate(c))
                    continue;   // unpaired

                if (c == '\n' || c == '\t')
                {
                    kept.Append(c);
                    continue;
                }

                if (c < 0x20 || (c >= 0x7F && c <= 0x9F))
                    continue;   // C0 (a carriage return too), DEL and C1

                if ((c >= '‪' && c <= '‮') || (c >= '⁦' && c <= '⁩') || c == '￾' || c == '￿')
                    continue;

                kept.Append(c);
            }

            string result = kept.ToString();
            if (Encoding.UTF8.GetByteCount(result) > maxBytes)
                return false;

            clean = result;
            return true;
        }

        /// <summary>
        /// The text of a profile written by UDP: cleaned like the capability's, and when it is somehow over the bound (a UDP string is a thousand bytes at most) the old text is kept.
        /// </summary>
        public static string CleanOrKeep(string text, string existing, int maxBytes)
        {
            return TryCleanText(text, maxBytes, out string clean) ? clean : existing;
        }

        /// <summary>
        /// The account type a profile shows: the custom type when the account has one (a caption, <c>profile.CustomType</c>), else the charter member number from the user flags
        /// (<c>(UserFlags &amp; 0xf00) &gt;&gt; 8</c>). The UDP <c>AvatarPropertiesReply</c> sends it as one byte or the caption's bytes (<see cref="CharterMemberBytes"/>), the capability as
        /// <c>charter_member</c> or <c>caption</c>.
        /// </summary>
        public static bool TryGetCaption(UserProfileData profile, out string caption, out int charterMember)
        {
            caption = profile.CustomType;
            charterMember = (profile.UserFlags & 0xf00) >> 8;
            return !string.IsNullOrEmpty(caption);
        }

        /// <summary>The <c>CharterMember</c> field of the UDP <c>AvatarPropertiesReply</c>.</summary>
        public static byte[] CharterMemberBytes(UserProfileData profile)
        {
            return TryGetCaption(profile, out string caption, out int member) ? Utils.StringToBytes(caption) : new byte[] { (byte)member };
        }
    }
}
