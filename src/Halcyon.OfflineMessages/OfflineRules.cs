using System;
using System.Globalization;
using System.Linq;
using System.Text;
using LibreMetaverse;

namespace Halcyon.OfflineMessages
{
    /// <summary>
    /// The pure rules of the offline message service: which dialogs are stored, how long each class lives, how text
    /// is cleaned on the way in, and how size is measured. No database and no state, so every rule is a unit test. Dialogs are named by
    /// <see cref="InstantMessageDialog"/> (the values come from the library), never by number.
    /// </summary>
    public static class OfflineRules
    {
        /// <summary>The most characters of a sender's name kept: the width of <c>offlines.fromAgentName</c> (core upgrade 6).</summary>
        public const int MaxNameCodePoints = 64;

        private static bool Is(byte dialog, InstantMessageDialog named)
        {
            return dialog == (byte)named;
        }

        /// <summary>
        /// Whether an instant message that could not be delivered is kept for the recipient: an ordinary message, a message from an object, the friendship
        /// dialogs (offer and both answers), the inventory dialogs (offer and both answers: an answer goes to a sender who may be offline), an object's inventory offer (<c>TaskInventoryOffered</c>), a group
        /// invitation and a group notice. A message from a group is kept only as an invitation or a notice: group chat is not (the group's own record is the
        /// history). Typing, teleport requests and lures, and everything else, are not.
        /// </summary>
        public static bool IsAllowed(byte dialog, bool fromGroup)
        {
            if (fromGroup)
                return Is(dialog, InstantMessageDialog.GroupInvitation) || Is(dialog, InstantMessageDialog.GroupNotice);

            return Is(dialog, InstantMessageDialog.MessageFromAgent)
                || Is(dialog, InstantMessageDialog.MessageFromObject)
                || Is(dialog, InstantMessageDialog.FriendshipOffered)
                || Is(dialog, InstantMessageDialog.FriendshipAccepted)
                || Is(dialog, InstantMessageDialog.FriendshipDeclined)
                || Is(dialog, InstantMessageDialog.InventoryOffered)
                || Is(dialog, InstantMessageDialog.InventoryAccepted)
                || Is(dialog, InstantMessageDialog.InventoryDeclined)
                || Is(dialog, InstantMessageDialog.TaskInventoryOffered)
                || Is(dialog, InstantMessageDialog.GroupInvitation)
                || Is(dialog, InstantMessageDialog.GroupNotice);
        }

        /// <summary>Days a message of this dialog is kept: a plain message, a message from an object, or the system class (everything else on the list).</summary>
        public static int TtlDays(byte dialog, OfflineSettings settings)
        {
            if (Is(dialog, InstantMessageDialog.MessageFromAgent))
                return settings.TtlDays;
            if (Is(dialog, InstantMessageDialog.MessageFromObject))
                return settings.TtlDaysObject;
            return settings.TtlDaysSystem;
        }

        /// <summary>
        /// Every dialog the service stores and a claim hands out, by number, whatever <c>fromGroup</c> says (the group combination is <see cref="IsAllowed"/>'s, and the region
        /// applies it again to what it is handed). The claim is an allow-list over this set: a row of any other dialog, one the website toolkit wrote or a number that is no
        /// dialog at all, is never handed out and stays until it expires. Nothing that must be refused is named, so a dialog added to the viewer protocol is refused by default.
        /// </summary>
        public static readonly System.Collections.Generic.IReadOnlyList<byte> AllowedDialogs = new byte[]
        {
            (byte)InstantMessageDialog.MessageFromAgent, (byte)InstantMessageDialog.MessageFromObject,
            (byte)InstantMessageDialog.FriendshipOffered, (byte)InstantMessageDialog.FriendshipAccepted, (byte)InstantMessageDialog.FriendshipDeclined,
            (byte)InstantMessageDialog.InventoryOffered, (byte)InstantMessageDialog.InventoryAccepted, (byte)InstantMessageDialog.InventoryDeclined,
            (byte)InstantMessageDialog.TaskInventoryOffered, (byte)InstantMessageDialog.GroupInvitation, (byte)InstantMessageDialog.GroupNotice,
        };

        /// <summary>Whether a claim may hand out a row of this dialog (the claim's SQL says the same with <c>dialogVal IN (<see cref="AllowedDialogs"/>)</c>).</summary>
        public static bool IsDeliverable(byte dialog)
        {
            return System.Linq.Enumerable.Contains(AllowedDialogs, dialog);
        }

        /// <summary>An ordinary message: the first kind that gives way when a mailbox is full.</summary>
        public static bool IsPlain(byte dialog)
        {
            return Is(dialog, InstantMessageDialog.MessageFromAgent);
        }

        /// <summary>A message from an object: the second kind that gives way when a mailbox is full.</summary>
        public static bool IsObject(byte dialog)
        {
            return Is(dialog, InstantMessageDialog.MessageFromObject);
        }

        /// <summary>
        /// The system class: friendship, inventory (an object's too), group invitation and notice, everything on the list that is neither a plain message nor one from an object.
        /// A recipient's mailbox holds at most <see cref="MaxSystemPerAgent"/> of them, and none is ever removed to make room.
        /// </summary>
        public static bool IsSystem(byte dialog)
        {
            return IsDeliverable(dialog) && !IsPlain(dialog) && !IsObject(dialog);
        }

        /// <summary>The dialogs of the system class, for the SQL that counts them.</summary>
        public static readonly System.Collections.Generic.IReadOnlyList<byte> SystemDialogs = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Where(AllowedDialogs, IsSystem));

        /// <summary>Half of the per-agent cap, at least one: what the system class may hold, so that a crowd of senders cannot push real mail out nor fill the whole box.</summary>
        public static int MaxSystemPerAgent(int maxPerAgent)
        {
            return Math.Max(1, maxPerAgent / 2);
        }

        /// <summary>
        /// Whether a message of this dialog may take unclaimed messages' places in a full mailbox: a plain message (a plain one's, then an object's) and the system class. A message from an
        /// object at the cap is refused. A removed message is always a plain one or one from an object, never the system class and never one a region holds.
        /// </summary>
        public static bool MakesRoom(byte dialog)
        {
            return IsPlain(dialog) || IsSystem(dialog);
        }

        /// <summary>
        /// Whether a message is a region's own, sent by nobody: "your object was returned". Every region of the grid sends these under the one empty id, so what is a sender's share would be the whole
        /// grid's. A viewer cannot send under it: a region takes the sender from the viewer's circuit.
        /// </summary>
        public static bool IsFromTheGrid(Guid from)
        {
            return from == Guid.Empty;
        }

        private static bool IsRemovedControl(char c)
        {
            // The non-characters go too: U+FFFE and U+FFFF cannot be written by an XML writer, and the answer of ReadOfflineMsgs is XML.
            return c <= '\u0008' || c == '\u000B' || c == '\u000C' || (c >= '\u000E' && c <= '\u001F') || c == '\u007F' || Halcyon.Framework.XmlSafeText.IsNonCharacter(c);
        }

        /// <summary>
        /// Text as it is stored: the control characters U+0000 to U+0008, U+000B, U+000C, U+000E to U+001F and U+007F are removed (tab, line feed and carriage
        /// return stay), the Unicode non-characters U+FDD0 to U+FDEF, U+FFFE and U+FFFF are removed (an XML writer cannot write the last two), a surrogate that has no partner is replaced by U+FFFD, and nothing else changes: no escaping, no trimming, no normalising.
        /// Escaping is the serialiser's job on the way out.
        /// </summary>
        public static string CleanText(string text)
        {
            if (String.IsNullOrEmpty(text))
                return text ?? String.Empty;

            StringBuilder cleaned = null;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                bool keep = true;
                char replacement = c;

                if (IsRemovedControl(c))
                {
                    keep = false;
                }
                else if (Char.IsHighSurrogate(c))
                {
                    if (i + 1 < text.Length && Char.IsLowSurrogate(text[i + 1]))
                    {
                        cleaned?.Append(c).Append(text[i + 1]);
                        i++;
                        continue;
                    }
                    replacement = '�';
                }
                else if (Char.IsLowSurrogate(c))
                {
                    replacement = '�';
                }

                if (keep && replacement == c)
                {
                    cleaned?.Append(c);
                    continue;
                }

                if (cleaned == null)
                    cleaned = new StringBuilder(text, 0, i, text.Length);
                if (keep)
                    cleaned.Append(replacement);
            }

            return cleaned == null ? text : cleaned.ToString();
        }

        /// <summary>
        /// A sender's name: cleaned like text, the bidirectional controls (U+200E, U+200F, U+202A to U+202E, U+2066 to U+2069) and U+0085 removed (a name made to
        /// read as another's), and cut at <paramref name="maxCodePoints"/> code points, never in the middle of a surrogate pair. Message text keeps them.
        /// </summary>
        public static string CleanName(string name, int maxCodePoints)
        {
            string cleaned = CleanText(name);
            if (cleaned.Any(IsBidiOrNextLine))
                cleaned = new string(cleaned.Where(c => !IsBidiOrNextLine(c)).ToArray());

            int length = 0;
            int count = 0;
            while (length < cleaned.Length && count < maxCodePoints)
            {
                length += Char.IsHighSurrogate(cleaned[length]) ? 2 : 1;
                count++;
            }

            return length >= cleaned.Length ? cleaned : cleaned.Substring(0, length);
        }

        private static bool IsBidiOrNextLine(char c)
        {
            return c == '\u0085' || c == '\u200E' || c == '\u200F' || (c >= '\u202A' && c <= '\u202E') || (c >= '\u2066' && c <= '\u2069');
        }

        /// <summary>The size of a text the way a limit is stated: bytes of UTF-8, so an emoji counts four.</summary>
        public static int Utf8Bytes(string text)
        {
            return Encoding.UTF8.GetByteCount(text ?? String.Empty);
        }

        /// <summary>
        /// A coordinate read from the toolkit's text column (<c>xPos</c>, <c>yPos</c>, <c>zPos</c> are <c>varchar(45)</c>): a finite number, read with the
        /// invariant culture, or zero for anything else, so a row the page wrote with odd text never fails the claim.
        /// </summary>
        public static float ParsePosition(string stored)
        {
            if (Single.TryParse(stored, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && !Single.IsNaN(value) && !Single.IsInfinity(value))
                return value;
            return 0f;
        }

        /// <summary>A coordinate as the text column holds it: the invariant culture's shortest round-trip form, never a comma.</summary>
        public static string FormatPosition(float value)
        {
            if (Single.IsNaN(value) || Single.IsInfinity(value))
                value = 0f;
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// The message of a stored row as the region should see it. A row the toolkit's page wrote has had <c>&lt;</c> turned into <c>&amp;lt;</c> (and only that),
        /// so that is all that is undone; a row the service wrote is text as it was sent and is never touched, so a literal <c>&amp;lt;</c> in it stays.
        /// </summary>
        public static string ReadStoredMessage(string stored, bool writtenByTheToolkit)
        {
            return writtenByTheToolkit ? stored.Replace("&lt;", "<") : stored;
        }
    }
}
