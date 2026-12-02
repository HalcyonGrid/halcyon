using System;
using System.Collections.Generic;
using System.Text;

namespace Halcyon.WireCompare.Leap
{
    /// <summary>
    /// The closed set of codes a harness operation's error is mapped to (brief 66). The patch words its errors in a few dozen sentences; the driver keeps **a code of this set and never the viewer's words**. A sentence it does not know
    /// (another version of the patch, or words around one of its own) is <c>refused</c>, so that an unknown error of a put counts toward the stop after two refused puts in a row; <c>other</c> is the code of an error with no words.
    /// </summary>
    internal static class HarnessCodes
    {
        public static IReadOnlyList<string> All { get; } = new[]
        {
            "no-leap-child", "not-in-world", "rlva", "busy", "too-many-objects", "rez-limit", "too-soon", "bad-argument", "kit-folder-missing", "kit-loading", "kit-item-missing", "kit-item-not-copyable", "outside-region",
            "timed-out", "region-changed", "object-gone", "not-in-view", "removed", "not-ready", "put-limit", "name-taken", "no-capability", "refused", "unknown-object", "touch-limit", "objects-loading", "other",
        };

        /// <summary>The code of a viewer's error sentence, as the patch's README words them.</summary>
        public static string CodeOf(string viewerError)
        {
            if (string.IsNullOrEmpty(viewerError))
                return "other";
            // The patch's own refusal of a request when no LEAP child runs; the viewer's event API may put its own words around it.
            if (viewerError.Contains("honoured only from a LEAP child", StringComparison.Ordinal))
                return "no-leap-child";
            return viewerError switch
            {
                "not in world" => "not-in-world",
                "refused by RLVa" => "rlva",
                "busy" => "busy",
                "too many objects" => "too-many-objects",
                "rez limit reached" => "rez-limit",
                "too soon" => "too-soon",
                "bad label" or "bad kind" or "bad offset" or "bad size" or "bad item" or "bad type" or "bad name" or "bad description" or "bad text" or "bad running" or "bad debug"
                    or "chat needs [\"on\"]" or "chat on needs [\"pump\"]" => "bad-argument",
                "kit folder not found" => "kit-folder-missing",
                "kit folder loading" => "kit-loading",
                "kit item not found" => "kit-item-missing",
                "kit item not a copyable object" => "kit-item-not-copyable",
                "outside the region" => "outside-region",
                "timed out" => "timed-out",
                "region changed" => "region-changed",
                "object gone" => "object-gone",
                "object not in view" => "not-in-view",
                "removed" => "removed",
                "not ready" => "not-ready",
                "put limit reached" => "put-limit",
                "touch limit reached" => "touch-limit",
                "objects still loading" => "objects-loading",
                "name taken by another type" => "name-taken",
                "no capability" => "no-capability",
                "refused" => "refused",
                "unknown object" => "unknown-object",
                // A sentence the driver does not know (a newer patch, words around one of its own) is a refusal, whatever it says: the viewer's words are never kept.
                _ => "refused",
            };
        }
    }

    /// <summary>
    /// The bounds of the patch's harness operations (brief 66), in one place: the driver refuses what the patch would refuse before it sends it, and the bundle reader holds a bundle to the same rules, so a bad bundle fails here and not in the
    /// viewer.
    /// </summary>
    internal static class HarnessLimits
    {
        public const int LabelMax = 32;
        public const int ItemNameMax = 63;
        public const int DescriptionMax = 127;
        public const int NotecardBytesMax = 63_000;
        public const int ScriptBytesMax = 64_000;
        public const double SizeMin = 0.01;
        public const double SizeMax = 10;
        public const double ForwardMin = 0.5;
        public const double ForwardMax = 5;
        public const double UpMin = -1;
        public const double UpMax = 3;

        /// <summary>The longest line the patch forwards, in characters.</summary>
        public const int LineMax = 1100;

        /// <summary><c>[a-z0-9-]</c>, 1 to 32: the label of a box (its name is <c>halcyon-check &lt;label&gt;</c>).</summary>
        public static bool IsLabel(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length > LabelMax)
                return false;
            foreach (char c in s)
            {
                if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-'))
                    return false;
            }

            return true;
        }

        /// <summary><c>[A-Za-z0-9 _.-]</c>, no space at either end: an item's name (1 to 63) or description (0 to 127).</summary>
        public static bool IsItemText(string s, int max, bool mayBeEmpty)
        {
            if (string.IsNullOrEmpty(s))
                return s != null && mayBeEmpty;
            if (s.Length > max || s[0] == ' ' || s[^1] == ' ')
                return false;
            foreach (char c in s)
            {
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == ' ' || c == '_' || c == '.' || c == '-'))
                    return false;
            }

            return true;
        }

        public static bool IsItemName(string s)
        {
            return IsItemText(s, ItemNameMax, false);
        }

        public static bool IsReal(double v, double lo, double hi)
        {
            return double.IsFinite(v) && v >= lo && v <= hi;
        }

        /// <summary>A notecard's or a script's text: no NUL, and the byte count in the patch's bounds (a script has at least one byte).</summary>
        public static bool IsText(string text, bool script)
        {
            if (text == null || text.Contains('\0', StringComparison.Ordinal))
                return false;
            long bytes = Encoding.UTF8.GetByteCount(text);
            return script ? bytes >= 1 && bytes <= ScriptBytesMax : bytes <= NotecardBytesMax;
        }
    }
}
