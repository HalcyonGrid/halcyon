using System;
using System.Collections.Generic;
using System.Reflection;
using LibreMetaverse;

namespace Halcyon.WireCompare.Signature
{
    /// <summary>One entry of the denylist: a field name whose value is never written, and why.</summary>
    internal sealed record DeniedField(string Name, string Reason);

    /// <summary>
    /// What may be written for a field of a LibreMetaverse message block, decided by its type and its name alone, so every message class is covered without a table per message (the walk is by
    /// reflection). The default is closed: a type this does not know is written as set or default and nothing else, and so is every vector, which is a position, a direction or a size
    /// in the world and never a value that must be compared.
    /// <list type="bullet">
    /// <item>ids become aliases, byte arrays their length;</item>
    /// <item>numbers are kept, except the denylist (<see cref="Denylist"/>, and the suffix rules in <see cref="IsDenied"/>): the circuit code, every address and port, places, chat channels, money, times;</item>
    /// <item>region handles become <c>region-N</c> aliases.</item>
    /// </list>
    /// The guide (docs/wire-comparison.md) lists each entry with its reason, and a test holds the guide's list to this one.
    /// </summary>
    internal static class FieldPolicy
    {
        /// <summary>Field names whose numbers are never written, by name across every message class.</summary>
        public static IReadOnlyList<DeniedField> Denylist { get; } = new DeniedField[]
        {
            new("Code", "the circuit code (UseCircuitCode, AddCircuitCode): with the agent and session ids it admits a client to a region"),
            new("CircuitCode", "the circuit code, in the agent blocks that repeat it"),
            new("ViewerCircuitCode", "the circuit code, in the region-to-region agent hand-over messages"),
            new("Channel", "a chat channel: a script's private channel is a kind of password (the marker channel is recognised before this, and its text is the only chat kept)"),
            new("ChatChannel", "a chat channel, as above"),
            new("Hash", "a script or asset hash"),
            new("PID", "a process id of a sender"),
            new("GridX", "a place on the grid"),
            new("GridY", "a place on the grid"),
            new("RedirectGridX", "a place on the grid"),
            new("RedirectGridY", "a place on the grid"),
            new("RegionX", "a place on the grid or in a region"),
            new("RegionY", "a place on the grid or in a region"),
            new("GlobalX", "a place on the grid"),
            new("GlobalY", "a place on the grid"),
            new("GlobalZ", "a place on the grid"),
            new("LocationX", "a place in a region"),
            new("LocationY", "a place in a region"),
            new("LocationZ", "a place in a region"),
            new("X", "a coordinate (map, parcel and coarse-location messages)"),
            new("Y", "a coordinate"),
            new("North", "a parcel or terrain edit's extent"),
            new("South", "a parcel or terrain edit's extent"),
            new("East", "a parcel or terrain edit's extent"),
            new("West", "a parcel or terrain edit's extent"),
            new("Left", "a parcel's extent"),
            new("Right", "a parcel's extent"),
            new("Top", "a parcel's extent"),
            new("Bottom", "a parcel's extent"),
            new("You", "the index of the owner's own avatar in a coarse location list (CoarseLocationUpdate keeps counts only)"),
            new("Prey", "the index of a tracked avatar in a coarse location list"),
            new("Balance", "the owner's money"),
            new("MoneyBalance", "the owner's money"),
            new("Amount", "an amount of money"),
            new("Money", "an amount of money"),
            new("TotalCredits", "the owner's money"),
            new("TotalDebits", "the owner's money"),
            new("Savings", "the owner's money"),
            new("Contribution", "a person's land contribution to a group (group member lists)"),
            new("Reputation", "a person's reputation score"),
            new("SquareMetersCredit", "the owner's land holdings"),
            new("SquareMetersCommitted", "the owner's land holdings"),
            new("CreationDate", "a wall-clock time"),
            new("ClaimDate", "a wall-clock time"),
            new("DateUTC", "a wall-clock time"),
            new("Timestamp", "a wall-clock time"),
            new("CovenantTimestamp", "a wall-clock time"),
            new("ExpirationDate", "a wall-clock time"),
            new("UnixTime", "a wall-clock time"),
            new("TransactionTime", "a wall-clock time"),
            new("StartTime", "a wall-clock time"),
            new("UsecSinceStart", "a time since a start the capture's own clock does not share"),
            new("ValidUntil", "a wall-clock time"),
            new("Time", "a time stamp"),
        };

        /// <summary>The suffix and substring rules, with their reasons, for the names the list above cannot spell out (<c>SimIP</c>, <c>ViewerIP</c>, <c>TargetPort</c>, ...).</summary>
        public static IReadOnlyList<DeniedField> DenyRules { get; } = new DeniedField[]
        {
            new("*IP", "every field whose name ends in IP: an address of a simulator, a viewer, a server or a target"),
            new("*Port", "every field whose name ends in Port: a UDP or TCP port"),
            new("*Address", "every field whose name contains Address: an e-mail or network address"),
        };

        private static readonly HashSet<string> DeniedNames = BuildDeniedNames();

        private static HashSet<string> BuildDeniedNames()
        {
            HashSet<string> set = new HashSet<string>(StringComparer.Ordinal);
            foreach (DeniedField d in Denylist)
                set.Add(d.Name);
            return set;
        }

        /// <summary>True when the field's number is never written, whatever its type (the denylist and its suffix rules).</summary>
        public static bool IsDenied(string fieldName)
        {
            return DeniedNames.Contains(fieldName)
                || fieldName.EndsWith("IP", StringComparison.Ordinal)
                || fieldName.EndsWith("Port", StringComparison.Ordinal)
                || fieldName.Contains("Address", StringComparison.Ordinal);
        }

        /// <summary>True for the 64-bit field that carries a region's handle: its place on the grid, written as a <c>region-N</c> alias.</summary>
        public static bool IsRegionHandle(FieldInfo field)
        {
            return field.FieldType == typeof(ulong) && (field.Name == "RegionHandle" || field.Name == "Handle");
        }

        public static FieldKind KindOf(FieldInfo field)
        {
            Type t = field.FieldType;
            if (t == typeof(UUID))
                return FieldKind.Alias;
            if (t == typeof(byte[]))
                return FieldKind.Bytes;
            if (IsRegionHandle(field))
                return FieldKind.Alias;
            if (t == typeof(bool) || t == typeof(byte) || t == typeof(sbyte) || t == typeof(short) || t == typeof(ushort) || t == typeof(int) || t == typeof(uint)
                || t == typeof(long) || t == typeof(ulong) || t == typeof(float) || t == typeof(double))
                return IsDenied(field.Name) ? FieldKind.Opaque : FieldKind.Number;

            // Vector3, Vector3d, Vector4, Quaternion and anything this does not know.
            return FieldKind.Opaque;
        }
    }
}
