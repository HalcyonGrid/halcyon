using System;

namespace Halcyon.OfflineMessages
{
    /// <summary>The pure rules of the offline message service (brief 37 decisions 6, 13 and 15). Stubs: the tests come first.</summary>
    public static class OfflineRules
    {
        public static bool IsAllowed(byte dialog, bool fromGroup) { throw new NotImplementedException(); }
        public static int TtlDays(byte dialog, OfflineSettings settings) { throw new NotImplementedException(); }
        public static bool IsPlain(byte dialog) { throw new NotImplementedException(); }
        public static bool MakesRoom(byte dialog) { throw new NotImplementedException(); }
        public static string CleanText(string text) { throw new NotImplementedException(); }
        public static string CleanName(string text, int maxCodePoints) { throw new NotImplementedException(); }
        public static int Utf8Bytes(string text) { throw new NotImplementedException(); }
        public static float ParsePosition(string stored) { throw new NotImplementedException(); }
        public static string FormatPosition(float value) { throw new NotImplementedException(); }
        public static string ReadStoredMessage(string stored, bool writtenByTheToolkit) { throw new NotImplementedException(); }
    }
}
