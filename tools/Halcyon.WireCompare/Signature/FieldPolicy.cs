using System;
using System.Collections.Generic;
using System.Reflection;
using LibreMetaverse;

namespace Halcyon.WireCompare.Signature
{
    /// <summary>One entry of the denylist: a field name whose value is never written, and why.</summary>
    internal sealed record DeniedField(string Name, string Reason);

    /// <summary>
    /// One entry of the reviewed allowlist: a field of a message whose value (its <c>min</c> and <c>max</c>, which are the value itself when a block is alone) a signature may hold, why that is safe, and what
    /// the comparer uses it for. The message is the name LibreMetaverse gives it (the packet class without its <c>Packet</c> suffix), the block and the field are LibreMetaverse's names.
    /// </summary>
    internal sealed record AllowedNumber(string Message, string Block, string Field, string Why)
    {
        public string Key => Message + "." + Block + "." + Field;
    }

    /// <summary>
    /// Which numeric fields have their value written. The default is closed: a number is a value only for a (message, block, field) on the allowlist, and never for a name on the denylist (belt and braces:
    /// an allowlist entry whose field name is denied is ignored). Every other number is only counted. The type of a field never opens it: a 64-bit field called ID, Flags or Size is as shut as any other.
    /// </summary>
    internal sealed class NumberPolicy
    {
        private readonly HashSet<string> _allowed = new HashSet<string>(StringComparer.Ordinal);
        private readonly Func<string, bool> _isDenied;

        public NumberPolicy(IEnumerable<AllowedNumber> allowed, Func<string, bool> isDenied)
        {
            foreach (AllowedNumber a in allowed)
                _allowed.Add(a.Key);
            _isDenied = isDenied;
        }

        /// <summary>The policy a reduction uses: the reviewed allowlist and the denylist.</summary>
        public static NumberPolicy Default { get; } = new NumberPolicy(FieldPolicy.Allowlist, FieldPolicy.IsDenied);

        public bool IsDenied(string field)
        {
            return _isDenied(field);
        }

        public bool WritesValue(string message, string block, string field)
        {
            return !_isDenied(field) && _allowed.Contains(message + "." + block + "." + field);
        }
    }

    /// <summary>
    /// What may be written for a field of a LibreMetaverse message block, decided by its message, block, name and type alone, so every message class is covered without a table per message (the walk is by
    /// reflection). The default is closed, and **numbers are default-deny**:
    /// <list type="bullet">
    /// <item>ids become aliases, byte arrays their length;</item>
    /// <item>a number is written as a value (<c>min</c> and <c>max</c>) only for a pair on the reviewed <see cref="Allowlist"/>; any other number is written only as <c>set</c> (how many blocks have it non-zero) and
    /// <c>d</c> (how many distinct values), and one on the denylist (<see cref="Denylist"/>, and the suffix rules in <see cref="IsDenied"/>: the circuit code, every address and port, places, chat channels, money, times) as <c>set</c> alone;</item>
    /// <item>every vector is <c>set</c> alone: a position, a direction or a size in the world is never a value that must be compared;</item>
    /// <item>region handles become <c>region-N</c> aliases.</item>
    /// </list>
    /// The guide (docs/wire-comparison.md) lists each entry of both lists with its reason, and a test holds the guide's lists to these.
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
            new("SunPhase", "the time of day of a place"),
            new("SunHour", "the time of day of a place"),
            new("SecPerDay", "the length of a place's day"),
            new("SecPerYear", "the length of a place's year"),
            new("SalePrice", "a price of land or an object"),
            new("Price", "a price"),
            new("PriceForListing", "a price"),
            new("ClaimPrice", "a price of land"),
            new("RentPrice", "a price of land"),
            new("PassPrice", "a price of land access"),
            new("OwnershipCost", "a price"),
            new("PricePerMeter", "a price of land"),
            new("DefaultPayPrice", "a price"),
            new("PayButton", "a price"),
            new("MinX", "a place on the grid"),
            new("MaxX", "a place on the grid"),
            new("MinY", "a place on the grid"),
            new("MaxY", "a place on the grid"),
            new("EstateID", "an estate, which names a place and its owner"),
            new("ParentEstateID", "an estate, which names a place and its owner"),
            new("KickedFromEstateID", "an estate, which names a place and its owner"),
            new("CRC", "a checksum of an item or object: it identifies the content"),
            new("MuteCRC", "a checksum of the owner's mute list"),
        };

        /// <summary>The suffix and substring rules, with their reasons, for the names the list above cannot spell out (<c>SimIP</c>, <c>ViewerIP</c>, <c>TargetPort</c>, ...).</summary>
        public static IReadOnlyList<DeniedField> DenyRules { get; } = new DeniedField[]
        {
            new("*IP", "every field whose name ends in IP: an address of a simulator, a viewer, a server or a target"),
            new("*Port", "every field whose name ends in Port: a UDP or TCP port"),
            new("*Address", "every field whose name contains Address: an e-mail or network address"),
        };

        /// <summary>
        /// The reviewed allowlist: every (message, block, field) whose value is written, and the only ones. Each entry says why the value is safe (it describes the protocol, the viewer's own input or a counter, never
        /// a place, a person, money, a time of day or content) and what the comparer uses it for (ADR 0041: the same scenario on Second Life and on Halcyon, side by side). **An entry is added only with the owner's
        /// say**, and a golden file (<c>tests/Halcyon.WireCompare.Tests/Golden/numbers-written.txt</c>) lists the result so that a new entry, or a LibreMetaverse release that changes a field, is a visible change.
        /// </summary>
        public static IReadOnlyList<AllowedNumber> Allowlist { get; } = new AllowedNumber[]
        {
            // The owner's own input and avatar state, per AgentUpdate.
            new("AgentUpdate", "AgentData", "ControlFlags", "the movement keys and modes the owner is pressing (walk, run, fly, turn): the viewer's own input; compared as the movement and the input a scenario produces"),
            new("AgentUpdate", "AgentData", "Flags", "the per-update flag byte (hide title, ...): the viewer's own setting; compared as avatar state"),
            new("AgentUpdate", "AgentData", "State", "the avatar's state byte (typing, editing): the viewer's own; compared as avatar state"),
            new("SetAlwaysRun", "AgentData", "AlwaysRun", "one bit, the owner's run mode: input; compared as movement state"),

            // The time dilation every object message carries (the simulator's own measure of how slow it runs).
            new("ObjectUpdate", "RegionData", "TimeDilation", "0 to 65535, the simulator's time dilation: a measure of the server, not of a place; compared as simulator load"),
            new("ImprovedTerseObjectUpdate", "RegionData", "TimeDilation", "as ObjectUpdate; compared as simulator load next to the owner's own updates"),
            new("ObjectUpdateCompressed", "RegionData", "TimeDilation", "as ObjectUpdate"),
            new("ObjectUpdateCached", "RegionData", "TimeDilation", "as ObjectUpdate"),

            // The protocol's own counters: ping and acknowledgement.
            new("StartPingCheck", "PingID", "PingID", "a one-byte counter that the reply repeats: compared as round trip time"),
            new("StartPingCheck", "PingID", "OldestUnacked", "the sender's oldest unacknowledged sequence number, written relative to the first sequence number seen from that sender on the circuit (an absolute number is the session's age): compared as how far behind acknowledgements run"),
            new("CompletePingCheck", "PingID", "PingID", "the repeated ping counter: pairs with StartPingCheck"),
            new("PacketAck", "Packets", "ID", "sequence numbers of the circuit, written relative to the first sequence number seen from the other side (the packet record's acked list holds them in full, relative as well): compared as acknowledgement time"),

            // The kind of a teleport (login, lure, home, ...): a few flag bits.
            new("TeleportStart", "Info", "TeleportFlags", "the kind of teleport as bits (via login, lure, home, ...): the scenario's own action; compared as the teleport sequence"),
            new("TeleportProgress", "Info", "TeleportFlags", "as TeleportStart"),
            new("TeleportFinish", "Info", "TeleportFlags", "as TeleportStart (the destination's address, port, handle and location in the same block are never written)"),
            new("TeleportLocal", "Info", "TeleportFlags", "as TeleportStart"),

            // Animation.
            new("AvatarAnimation", "AnimationList", "AnimSequenceID", "the sequence number the region gives a started animation, written relative to the first one seen for that message and avatar (an absolute number is the session's age; the animation's id is an alias or a public name): compared as animation start order"),
            new("ObjectAnimation", "AnimationList", "AnimSequenceID", "as AvatarAnimation"),
            new("AgentAnimation", "AnimationList", "StartAnim", "one bit, start or stop an animation: the owner's own action"),

            // The viewer's counters and settings messages: when the viewer sent a new generation.
            new("AgentFOV", "FOVBlock", "GenCounter", "a counter of the viewer's own, incremented per message, written relative to the first value seen (an absolute counter is the session's age): compared as the viewer's settings traffic"),
            new("AgentHeightWidth", "HeightWidthBlock", "GenCounter", "as AgentFOV (the height and width of the window are never written: a screen is a fingerprint)"),
            new("AgentThrottle", "Throttle", "GenCounter", "as AgentFOV (the throttles are bytes: a length)"),
            new("AgentPause", "AgentData", "SerialNum", "the viewer's own serial number of its pause, written relative to the first one seen (AgentPause and AgentResume share the base): pairs with AgentResume; compared as region crossing and window events"),
            new("AgentResume", "AgentData", "SerialNum", "as AgentPause"),
            new("RegionHandshakeReply", "RegionInfo", "Flags", "the viewer's reply flags (the viewer's own capabilities, such as object cache use); compared as the handshake"),

            // The kind of a chat or message line.
            new("ChatFromViewer", "ChatData", "Type", "the kind of line (whisper, say, shout, typing start, typing stop), never the channel or the text: compared as the owner's chat actions"),
            new("ChatFromSimulator", "ChatData", "SourceType", "the kind of speaker (avatar, object, system): compared as chat kinds"),
            new("ChatFromSimulator", "ChatData", "ChatType", "the kind of line, as ChatFromViewer"),
            new("ChatFromSimulator", "ChatData", "Audible", "whether the line is audible, fully, barely or not"),
            new("ImprovedInstantMessage", "MessageBlock", "Dialog", "the kind of instant message (text, typing, offer, teleport lure, ...), never the text, the sender or the estate: compared as which message kinds a scenario causes"),
            new("ViewerEffect", "Effect", "Type", "the kind of viewer effect (look at, point at, beam, ...): a small code; compared as the owner's own and others' attention cues, never where they point"),

            // The world's protocol framing, not its content.
            new("LayerData", "LayerID", "Type", "the kind of terrain patch (land, wind, clouds, water, ...): compared as the terrain stream's cadence (the patch data is a length)"),
            new("ParcelOverlay", "ParcelData", "SequenceID", "which of the few chunks of the overlay this is (0 to 3): compared as the overlay's delivery"),
            new("RequestMultipleObjects", "ObjectData", "CacheMissType", "why the viewer asks (not in its cache, or a full update): compared as the viewer's object cache use (the object ids are aliases)"),
            new("RequestImage", "RequestImage", "DiscardLevel", "the texture detail level the viewer asks for: the viewer's own; compared as texture traffic"),
            new("RequestImage", "RequestImage", "Type", "the kind of image request (normal, avatar bake, ...): compared as texture traffic"),
            new("ImageData", "ImageID", "Codec", "the image codec byte of a texture's first packet (the size and packet count, which identify a texture, are never written)"),
        };

        /// <summary>
        /// The numbers the object messages' per-object entries (<c>o</c>) hold: they are made by the walker, not by the generic field path, and are the one other place a number of a message is written. Listed so
        /// that the golden file, the guide and the canary see them too. A field written <c>Data[n]</c> is one byte read out of a byte field (the field itself is only a length everywhere else): the state byte
        /// and the avatar flag of a terse block, and the PCode of a compressed one.
        /// </summary>
        public static IReadOnlyList<AllowedNumber> ObjectEntryNumbers { get; } = new AllowedNumber[]
        {
            new("ObjectUpdate", "ObjectData", "PCode", "the kind of object (avatar, primitive, grass, tree, ...): a small code; compared as how many of each kind arrive"),
            new("ObjectUpdate", "ObjectData", "UpdateFlags", "the update's flag bits (the viewer's rights over the object, physics, scripts, ...): compared as update kinds"),
            new("ObjectUpdateCompressed", "ObjectData", "UpdateFlags", "as ObjectUpdate"),
            new("ObjectUpdateCached", "ObjectData", "UpdateFlags", "as ObjectUpdate"),
            new("ImprovedTerseObjectUpdate", "ObjectData", "Data[4]", "the state byte of a terse block (the flags of an object entry; of an avatar, its sit and typing state): one byte read out of Data, for every block; compared as update kinds"),
            new("ImprovedTerseObjectUpdate", "ObjectData", "Data[5]", "the agent flag of a terse block, written only as kind 47 (avatar) or nothing: one byte read out of Data, never its value; compared as how many avatars and objects arrive"),
            new("ObjectUpdateCompressed", "ObjectData", "Data[20]", "the PCode of a compressed block (the kind of object, as ObjectUpdate's): one byte read out of Data; compared as how many of each kind arrive"),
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

        /// <summary>The message's name as a signature writes it: LibreMetaverse's packet class without its <c>Packet</c> suffix (it is the <c>PacketType</c> name too).</summary>
        public static string MessageName(Type packetType)
        {
            string name = packetType.Name;
            return name.EndsWith("Packet", StringComparison.Ordinal) ? name.Substring(0, name.Length - "Packet".Length) : name;
        }

        public static bool IsNumeric(Type t)
        {
            return t == typeof(bool) || t == typeof(byte) || t == typeof(sbyte) || t == typeof(short) || t == typeof(ushort) || t == typeof(int) || t == typeof(uint)
                || t == typeof(long) || t == typeof(ulong) || t == typeof(float) || t == typeof(double);
        }

        /// <summary>What a field of a message's block is written as. A number is a value only on the policy's allowlist, a count otherwise, and set-or-default when its name is denied.</summary>
        public static FieldKind KindOf(string message, string block, FieldInfo field, NumberPolicy policy)
        {
            Type t = field.FieldType;
            if (t == typeof(UUID))
                return FieldKind.Alias;
            if (t == typeof(byte[]))
                return FieldKind.Bytes;
            if (IsRegionHandle(field))
                return FieldKind.Alias;
            if (IsNumeric(t))
            {
                if (policy.IsDenied(field.Name))
                    return FieldKind.Opaque;
                return policy.WritesValue(message, block, field.Name) ? FieldKind.Number : FieldKind.Count;
            }

            // Vector3, Vector3d, Vector4, Quaternion and anything this does not know.
            return FieldKind.Opaque;
        }

        public static FieldKind KindOf(Type packetType, string block, FieldInfo field)
        {
            return KindOf(MessageName(packetType), block, field, NumberPolicy.Default);
        }
    }
}
