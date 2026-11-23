using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using LibreMetaverse;
using LibreMetaverse.Packets;

namespace Halcyon.WireCompare.Signature
{
    /// <summary>
    /// A circuit's sequence numbers are absolute counters that grow with the session's age, so none is written as it is: each is written relative to the first number seen on the circuit in that direction
    /// (the first reference counts, whether a packet's own number or an acknowledgement or ping that names one). The base is set by whatever comes first, so the same capture always gives the same output.
    /// </summary>
    internal sealed class SequenceBases
    {
        private readonly Dictionary<(int circuit, bool outbound), long> _first = new Dictionary<(int, bool), long>();

        /// <summary>The number relative to the first of <paramref name="outbound"/> numbers on the circuit.</summary>
        public long Relative(int circuit, bool outbound, long absolute)
        {
            if (!_first.TryGetValue((circuit, outbound), out long first))
            {
                first = absolute;
                _first[(circuit, outbound)] = first;
            }

            return absolute - first;
        }
    }

    /// <summary>What the walk of one packet may learn from and change: the aliases, the owner's agent id and the own avatar's local id on each circuit.</summary>
    internal sealed class ReducerState
    {
        public ReducerState(int maxAliasSlots, NumberPolicy policy = null)
        {
            Aliases = new AliasTable(maxAliasSlots);
            Policy = policy ?? NumberPolicy.Default;
        }

        /// <summary>Which numbers are written as values: the reviewed allowlist, except in a test that checks the checks.</summary>
        public NumberPolicy Policy { get; }

        public AliasTable Aliases { get; }

        /// <summary>The first sequence number seen on each circuit and direction: every sequence number is written relative to it.</summary>
        public SequenceBases Bases { get; } = new SequenceBases();

        /// <summary>The first animation sequence id of each (message, sender): the ids are written relative to it.</summary>
        public Dictionary<(string message, UUID sender), int> AnimationBases { get; } = new Dictionary<(string, UUID), int>();

        private const int MaxAnimationBases = 100_000;

        private readonly Dictionary<string, long> _counterBases = new Dictionary<string, long>(StringComparer.Ordinal);

        /// <summary>A viewer's own counter (a generation counter, a pause serial number) relative to the first value seen under the same key: an absolute counter is the session's age.</summary>
        public long RelativeCounter(string key, long value)
        {
            if (!_counterBases.TryGetValue(key, out long first))
            {
                first = value;
                _counterBases[key] = first;
            }

            return value - first;
        }

        /// <summary>The animation sequence id relative to the first one seen for the same message and sender. Past the bound every new sender shares one base, so a crafted capture cannot grow the table.</summary>
        public long RelativeAnimation(string message, UUID sender, int value)
        {
            (string, UUID) key = (message, sender);
            if (!AnimationBases.ContainsKey(key) && AnimationBases.Count >= MaxAnimationBases)
                key = (message, UUID.Zero);
            if (!AnimationBases.TryGetValue(key, out int first))
            {
                first = value;
                AnimationBases[key] = first;
            }

            return (long)value - first;
        }

        /// <summary>The owner's agent id: the one the viewer puts in its own messages.</summary>
        public UUID? AgentId { get; set; }

        public UUID? SessionId { get; set; }

        /// <summary>True for <c>reduce --share-safe</c>: the walk drops what a region shows (see <see cref="Signature.ShareSafe"/>).</summary>
        public bool ShareSafe { get; set; }

        /// <summary>
        /// The origin of the own positions, per circuit: the owner's first own position of the stay on that circuit. The first sample of a stay is a home or a landing point, a sky platform's height names a
        /// place, and across a border the difference between two origins is the region's width, so no origin is shared between circuits and no absolute position is ever written. A stay ends when the
        /// owner's local id is forgotten (see <see cref="ForgetSelf"/>) or after a local teleport.
        /// </summary>
        public Dictionary<int, float[]> OwnOrigins { get; } = new Dictionary<int, float[]>();

        /// <summary>The owner's own avatar's local id on each circuit (learned from the <c>ObjectUpdate</c> whose full id is the agent id). At most one circuit holds it at a time (see <see cref="LearnSelf"/>).</summary>
        public Dictionary<int, uint> SelfLocal { get; } = new Dictionary<int, uint>();

        /// <summary>
        /// The owner's own avatar is the one with this local id on this circuit. A new local id (the first, or another one) begins a stay: the circuit's origin is dropped, and the owner is in one region
        /// only, so the id held on every other circuit is forgotten (TeleportFinish and CrossedRegion travel on the event queue and never appear in a UDP capture, so nothing else says the owner left it; a region
        /// reuses its local ids, and an avatar that later takes the old number is somebody else).
        /// </summary>
        public void LearnSelf(int circuit, uint local)
        {
            if (SelfLocal.TryGetValue(circuit, out uint known))
            {
                if (known == local)
                {
                    Aliases.SetSelfLocal(circuit, local);
                    return;
                }

                Aliases.ForgetLocal(circuit, known);
            }

            foreach (int other in SelfLocal.Keys.ToArray())
            {
                if (other != circuit)
                    ForgetSelf(other);
            }

            OwnOrigins.Remove(circuit);
            SelfLocal[circuit] = local;
            Aliases.SetSelfLocal(circuit, local);
        }

        /// <summary>The owner's stay on this circuit is over: the local id is no longer the owner's, and the next own position starts a new origin.</summary>
        public void ForgetSelf(int circuit)
        {
            OwnOrigins.Remove(circuit);
            if (SelfLocal.Remove(circuit, out uint local))
                Aliases.ForgetLocal(circuit, local);
        }
    }

    /// <summary>
    /// The shape of a message: its blocks and, for each field, what a signature may say about it (<see cref="FieldPolicy"/>). Written once, by reflection over LibreMetaverse's
    /// message classes (a message is a set of block fields, each a block or an array of blocks, each block a set of public fields), so every message class is covered and none is skipped.
    /// </summary>
    internal static class ShapeWalker
    {
        private sealed class BlockInfo
        {
            public string Name;
            public FieldInfo PacketField;
            public bool IsArray;
            public FieldInfo[] Fields;
            public FieldKind[] Kinds;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<NumberPolicy, ConcurrentDictionary<Type, BlockInfo[]>> Caches = new();
        private const int DistinctCap = 1024;

        /// <summary>The PCode of an avatar in the object messages.</summary>
        private const int AvatarPCode = 47;

        private static BlockInfo[] InfoOf(Type packetType, NumberPolicy policy)
        {
            return Caches.GetValue(policy, _ => new ConcurrentDictionary<Type, BlockInfo[]>()).GetOrAdd(packetType, t =>
            {
                string message = FieldPolicy.MessageName(t);
                List<BlockInfo> blocks = new List<BlockInfo>();
                foreach (FieldInfo f in t.GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    Type blockType = f.FieldType.IsArray ? f.FieldType.GetElementType() : f.FieldType;
                    FieldInfo[] fields = blockType.GetFields(BindingFlags.Public | BindingFlags.Instance);
                    blocks.Add(new BlockInfo
                    {
                        Name = f.Name,
                        PacketField = f,
                        IsArray = f.FieldType.IsArray,
                        Fields = fields,
                        Kinds = fields.Select(fld => FieldPolicy.KindOf(message, f.Name, fld, policy)).ToArray(),
                    });
                }

                return blocks.ToArray();
            });
        }

        private static object[] Instances(BlockInfo block, Packet packet)
        {
            object value = block.PacketField.GetValue(packet);
            if (value == null)
                return Array.Empty<object>();
            if (block.IsArray)
                return ((Array)value).Cast<object>().Where(o => o != null).ToArray();
            return new[] { value };
        }

        /// <summary>
        /// Learns the owner's roles from a message the viewer sent: <c>UseCircuitCode</c> names the agent and the session, and every other message the viewer sends opens with them in its
        /// <c>AgentData</c> block.
        /// </summary>
        public static void LearnRoles(Packet packet, bool outbound, ReducerState state)
        {
            if (!outbound)
                return;

            UUID agent = UUID.Zero;
            UUID session = UUID.Zero;
            if (packet is UseCircuitCodePacket ucc)
            {
                agent = ucc.CircuitCode.ID;
                session = ucc.CircuitCode.SessionID;
            }
            else
            {
                foreach (BlockInfo block in InfoOf(packet.GetType(), state.Policy))
                {
                    if (block.Name != "AgentData" || block.IsArray)
                        continue;
                    object data = block.PacketField.GetValue(packet);
                    if (data == null)
                        continue;
                    foreach (FieldInfo f in block.Fields)
                    {
                        if (f.FieldType != typeof(UUID))
                            continue;
                        if (f.Name == "AgentID")
                            agent = (UUID)f.GetValue(data);
                        else if (f.Name == "SessionID")
                            session = (UUID)f.GetValue(data);
                    }
                }
            }

            if (agent != UUID.Zero && state.AgentId == null)
            {
                state.AgentId = agent;
                state.Aliases.SetRole(agent, "self");
            }

            if (session != UUID.Zero && state.SessionId == null)
            {
                state.SessionId = session;
                state.Aliases.SetRole(session, "session");
            }
        }

        /// <summary>Walks the message and adds its blocks to the record's shape. The own avatar's terse update, when the message carries one, goes into <c>record.Own</c>.</summary>
        public static void Walk(Packet packet, int circuit, bool outbound, ReducerState state, PacketRecord record)
        {
            foreach (BlockInfo block in InfoOf(packet.GetType(), state.Policy))
            {
                object[] instances = Instances(block, packet);
                BlockShape shape = new BlockShape { Name = block.Name, Count = instances.Length };
                if (!Special(packet, block, instances, circuit, outbound, state, shape, record))
                    Generic(block, instances, state, shape, Relative(packet, block, circuit, outbound, state));
                record.Shape.Add(shape);
            }

            if (state.ShareSafe)
                Signature.ShareSafe.Apply(FieldPolicy.MessageName(packet.GetType()), record);

            if (!outbound)
                ForgetTheOwnerWhenHeLeaves(packet, circuit, state);
        }

        /// <summary>
        /// The owner's own local id is only good while the owner is in that region. A region reuses its local ids, so when the owner leaves (his avatar is killed, the simulator is disabled, a teleport
        /// finishes or a crossing is made) or arrives (<c>AgentMovementComplete</c> opens a new stay on the circuit), the id is forgotten: the next block under the same number is somebody else's.
        /// Done after the message is walked, so the message itself still shows what it said.
        /// </summary>
        private static void ForgetTheOwnerWhenHeLeaves(Packet packet, int circuit, ReducerState state)
        {
            switch (packet)
            {
                case KillObjectPacket kill:
                    if (state.SelfLocal.TryGetValue(circuit, out uint mine) && kill.ObjectData != null && kill.ObjectData.Any(b => b != null && b.ID == mine))
                        state.ForgetSelf(circuit);
                    break;

                case DisableSimulatorPacket:
                    state.ForgetSelf(circuit);
                    state.Aliases.ForgetLocals(circuit);
                    break;

                case AgentMovementCompletePacket:
                    // The owner arrives in this region, so he is in no other: every circuit's id is forgotten, and this circuit's locals are a new region's.
                    foreach (int c in state.SelfLocal.Keys.ToArray())
                        state.ForgetSelf(c);
                    state.OwnOrigins.Remove(circuit);
                    state.Aliases.ForgetLocals(circuit);
                    break;

                case TeleportFinishPacket:
                case CrossedRegionPacket:
                    foreach (int c in state.SelfLocal.Keys.ToArray())
                        state.ForgetSelf(c);
                    break;

                case TeleportLocalPacket:
                    // The owner is where he was, at a new place: the landing is not written as a distance from where the stay began.
                    state.OwnOrigins.Remove(circuit);
                    break;
            }
        }

        /// <summary>
        /// The fields of a block that hold a counter of the session (a circuit's own sequence numbers and the animation sequence ids): their values are made relative before they are summarised.
        /// Null when the block has none.
        /// </summary>
        private static Func<FieldInfo, Func<object, object>> Relative(Packet packet, BlockInfo block, int circuit, bool outbound, ReducerState state)
        {
            switch (packet)
            {
                case PacketAckPacket when block.Name == "Packets":
                    // The ids are the other direction's sequence numbers.
                    return f => f.Name == "ID" ? v => state.Bases.Relative(circuit, !outbound, Convert.ToInt64(v)) : null;
                case StartPingCheckPacket when block.Name == "PingID":
                    // The sender's own oldest unacknowledged number: the sender's direction.
                    return f => f.Name == "OldestUnacked" ? v => state.Bases.Relative(circuit, outbound, Convert.ToInt64(v)) : null;
                case AvatarAnimationPacket a when block.Name == "AnimationList":
                    return f => f.Name == "AnimSequenceID" ? v => state.RelativeAnimation("AvatarAnimation", a.Sender.ID, Convert.ToInt32(v)) : null;
                case ObjectAnimationPacket o when block.Name == "AnimationList":
                    return f => f.Name == "AnimSequenceID" ? v => state.RelativeAnimation("ObjectAnimation", o.Sender.ID, Convert.ToInt32(v)) : null;
                default:
                    // The viewer's own counters: a generation counter per settings message, and the serial number that a pause and its resume share.
                    string message = FieldPolicy.MessageName(packet.GetType());
                    if (SessionCounters.TryGetValue((message, block.Name), out (string field, string key) counter))
                        return f => f.Name == counter.field ? v => state.RelativeCounter(counter.key, Convert.ToInt64(v)) : null;
                    return null;
            }
        }

        private static readonly Dictionary<(string message, string block), (string field, string key)> SessionCounters = new Dictionary<(string, string), (string, string)>
        {
            [("AgentFOV", "FOVBlock")] = ("GenCounter", "AgentFOV.GenCounter"),
            [("AgentHeightWidth", "HeightWidthBlock")] = ("GenCounter", "AgentHeightWidth.GenCounter"),
            [("AgentThrottle", "Throttle")] = ("GenCounter", "AgentThrottle.GenCounter"),
            [("AgentPause", "AgentData")] = ("SerialNum", "PauseSerial"),
            [("AgentResume", "AgentData")] = ("SerialNum", "PauseSerial"),
        };

        private static void Generic(BlockInfo block, object[] instances, ReducerState state, BlockShape shape, Func<FieldInfo, Func<object, object>> relative)
        {
            for (int i = 0; i < block.Fields.Length; i++)
            {
                FieldAccumulator acc = new FieldAccumulator(block.Fields[i], block.Kinds[i], relative?.Invoke(block.Fields[i]));
                foreach (object instance in instances)
                    acc.Add(block.Fields[i].GetValue(instance), state);
                FieldShape field = acc.ToShape();
                if (field != null)
                    shape.Fields.Add(field);
            }
        }

        #region The messages that carry other people

        /// <summary>
        /// The object messages and the avatar messages keep, for a block that is not the owner's own avatar's, only its alias, its kind, its flags and its size, and the
        /// coarse locations keep only counts. Returns true when the block was handled here.
        /// </summary>
        private static bool Special(Packet packet, BlockInfo block, object[] instances, int circuit, bool outbound, ReducerState state, BlockShape shape, PacketRecord record)
        {
            switch (packet)
            {
                case ObjectUpdatePacket when block.Name == "ObjectData":
                    foreach (ObjectUpdatePacket.ObjectDataBlock b in instances)
                    {
                        // The owner's avatar is the region's own account of it: an avatar (PCode 47) that carries the owner's id, from the region.
                        if (!outbound && b.PCode == AvatarPCode && state.AgentId != null && b.FullID == state.AgentId.Value)
                            state.LearnSelf(circuit, b.ID);

                        shape.Objects.Add(new ObjectEntry { Alias = state.Aliases.LocalAlias(circuit, b.ID), Kind = b.PCode, Flags = b.UpdateFlags, Size = b.ObjectData?.Length ?? 0, IsSelf = IsSelf(state, circuit, b.ID) });
                    }

                    return true;

                case ImprovedTerseObjectUpdatePacket terse when block.Name == "ObjectData":
                    foreach (ImprovedTerseObjectUpdatePacket.ObjectDataBlock b in instances)
                    {
                        uint? local = TerseDecoder.LocalId(b.Data);
                        bool avatar = b.Data != null && b.Data.Length > 5 && b.Data[5] != 0;
                        shape.Objects.Add(new ObjectEntry
                        {
                            Alias = local.HasValue ? state.Aliases.LocalAlias(circuit, local.Value) : state.Aliases.LocalAlias(circuit, 0),
                            Kind = avatar ? 47 : (int?)null,
                            Flags = b.Data != null && b.Data.Length > 4 ? (uint?)b.Data[4] : null,
                            Size = (b.Data?.Length ?? 0) + (b.TextureEntry?.Length ?? 0),
                            IsSelf = local.HasValue && IsSelf(state, circuit, local.Value),
                        });

                        if (!outbound && local.HasValue && state.SelfLocal.TryGetValue(circuit, out uint mine) && mine == local.Value)
                        {
                            TerseBlock decoded = TerseDecoder.Decode(b.Data);
                            // A damaged or crafted block can decode to NaN or infinity, which a signature cannot hold: it is left out. The own record is an avatar's block (the agent flag).
                            if (decoded != null && decoded.IsAvatar && AllFinite(decoded.Position) && AllFinite(decoded.Velocity) && AllFinite(decoded.Acceleration) && AllFinite(decoded.Rotation) && AllFinite(decoded.AngularVelocity))
                            {
                                bool starts = !state.OwnOrigins.TryGetValue(circuit, out float[] origin);
                                if (starts)
                                {
                                    origin = (float[])decoded.Position.Clone();
                                    state.OwnOrigins[circuit] = origin;
                                }

                                record.Own = new OwnUpdate
                                {
                                    StartsOrigin = starts,
                                    Position = new[] { decoded.Position[0] - origin[0], decoded.Position[1] - origin[1], decoded.Position[2] - origin[2] },
                                    Velocity = decoded.Velocity,
                                    Acceleration = decoded.Acceleration,
                                    Rotation = decoded.Rotation,
                                    AngularVelocity = decoded.AngularVelocity,
                                    TimeDilation = terse.RegionData.TimeDilation / 65535.0,
                                };
                            }
                        }
                    }

                    return true;

                case ObjectUpdateCompressedPacket when block.Name == "ObjectData":
                    foreach (ObjectUpdateCompressedPacket.ObjectDataBlock b in instances)
                    {
                        // The compressed form opens with the full id (16), the local id (4) and the PCode (1).
                        byte[] data = b.Data;
                        uint local = 0;
                        int? kind = null;
                        if (data != null && data.Length >= 21)
                        {
                            UUID full = new UUID(data, 0);
                            local = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(16));
                            kind = data[20];
                            if (!outbound && kind == AvatarPCode && state.AgentId != null && full == state.AgentId.Value)
                                state.LearnSelf(circuit, local);
                        }

                        shape.Objects.Add(new ObjectEntry { Alias = state.Aliases.LocalAlias(circuit, local), Kind = kind, Flags = b.UpdateFlags, Size = data?.Length ?? 0, IsSelf = IsSelf(state, circuit, local) });
                    }

                    return true;

                case ObjectUpdateCachedPacket when block.Name == "ObjectData":
                    foreach (ObjectUpdateCachedPacket.ObjectDataBlock b in instances)
                        shape.Objects.Add(new ObjectEntry { Alias = state.Aliases.LocalAlias(circuit, b.ID), Flags = b.UpdateFlags, Size = 0, IsSelf = IsSelf(state, circuit, b.ID) });
                    return true;

                case KillObjectPacket when block.Name == "ObjectData":
                    foreach (KillObjectPacket.ObjectDataBlock b in instances)
                        shape.Objects.Add(new ObjectEntry { Alias = state.Aliases.LocalAlias(circuit, b.ID), Size = 0, IsSelf = IsSelf(state, circuit, b.ID) });
                    return true;

                case AvatarAnimationPacket animation:
                    if (block.Name == "AnimationSourceList" || block.Name == "PhysicalAvatarEventList")
                        return true;
                    if (block.Name == "AnimationList")
                        return !(state.AgentId != null && animation.Sender.ID == state.AgentId.Value);
                    return false;

                case AvatarAppearancePacket appearance when block.Name == "VisualParam":
                    // The visual parameters are an avatar's shape, one byte each: how many are set and how many differ is a fingerprint of another person's appearance, so for anybody but the owner only the
                    // length (the block count) is kept.
                    return !(state.AgentId != null && appearance.Sender.ID == state.AgentId.Value);

                case CoarseLocationUpdatePacket:
                    return true;

                default:
                    return false;
            }
        }

        #endregion

        private static bool IsSelf(ReducerState state, int circuit, uint local)
        {
            return state.SelfLocal.TryGetValue(circuit, out uint mine) && mine == local;
        }

        private static bool AllFinite(float[] values)
        {
            foreach (float v in values)
            {
                if (!float.IsFinite(v))
                    return false;
            }

            return true;
        }

        #region Field summaries

        private sealed class FieldAccumulator
        {
            private readonly FieldInfo _field;
            private readonly FieldKind _kind;
            private readonly bool _isFloat;
            private readonly bool _isSingle;
            private readonly Func<object, object> _map;
            private int _set;
            private bool _any;
            private readonly HashSet<decimal> _ints = new HashSet<decimal>();
            private readonly HashSet<double> _floats = new HashSet<double>();
            private readonly List<AliasRef> _aliases = new List<AliasRef>();
            private decimal _intMin;
            private decimal _intMax;
            private double _floatMin;
            private double _floatMax;
            private int _lengthMin = int.MaxValue;
            private int _lengthMax;

            public FieldAccumulator(FieldInfo field, FieldKind kind, Func<object, object> map)
            {
                _field = field;
                _kind = kind;
                _map = map;
                _isFloat = field.FieldType == typeof(float) || field.FieldType == typeof(double);
                _isSingle = field.FieldType == typeof(float);
            }

            public void Add(object value, ReducerState state)
            {
                switch (_kind)
                {
                    case FieldKind.Number:
                    case FieldKind.Count:
                        AddNumber(_map == null ? value : _map(value));
                        break;

                    case FieldKind.Alias:
                        if (value is UUID id)
                        {
                            if (id == UUID.Zero)
                                break;
                            _set++;
                            AddAlias(state.Aliases.Alias(id));
                        }
                        else if (value is ulong handle && handle != 0)
                        {
                            _set++;
                            AddAlias(state.Aliases.RegionAlias(handle));
                        }

                        break;

                    case FieldKind.Bytes:
                    {
                        int length = (value as byte[])?.Length ?? 0;
                        if (length > 0)
                            _set++;
                        _lengthMin = Math.Min(_lengthMin, length);
                        _lengthMax = Math.Max(_lengthMax, length);
                        break;
                    }

                    default:
                        if (IsNonDefault(value))
                            _set++;
                        break;
                }
            }

            private static bool IsNonDefault(object value)
            {
                switch (value)
                {
                    case null:
                        return false;
                    case bool flag:
                        return flag;
                    case float f:
                        return !float.IsFinite(f) || f != 0;
                    case double d:
                        return !double.IsFinite(d) || d != 0;
                }

                Type t = value.GetType();
                if (t.IsPrimitive)
                    return Convert.ToDecimal(value) != 0;
                return !value.Equals(Activator.CreateInstance(t));
            }

            private void AddAlias(AliasRef alias)
            {
                if (_aliases.Count < DistinctCap && !_aliases.Contains(alias))
                    _aliases.Add(alias);
            }

            private void AddNumber(object value)
            {
                if (_isFloat)
                {
                    double d = Convert.ToDouble(value);
                    if (!double.IsFinite(d))
                    {
                        _set++;
                        return;
                    }

                    if (d != 0)
                        _set++;
                    if (!_any)
                    {
                        _floatMin = _floatMax = d;
                    }
                    else
                    {
                        _floatMin = Math.Min(_floatMin, d);
                        _floatMax = Math.Max(_floatMax, d);
                    }

                    _any = true;
                    if (_floats.Count < DistinctCap)
                        _floats.Add(d);
                    return;
                }

                decimal v = value is bool flag ? (flag ? 1 : 0) : Convert.ToDecimal(value);
                if (v != 0)
                    _set++;
                if (!_any)
                {
                    _intMin = _intMax = v;
                }
                else
                {
                    _intMin = Math.Min(_intMin, v);
                    _intMax = Math.Max(_intMax, v);
                }

                _any = true;
                if (_ints.Count < DistinctCap)
                    _ints.Add(v);
            }

            /// <summary>The field's summary, or null when it was at its default in every block (a field that is absent is at its default).</summary>
            public FieldShape ToShape()
            {
                if (_set == 0)
                    return null;
                FieldShape shape = new FieldShape { Name = _field.Name, Kind = _kind, Set = _set, IsFloat = _isFloat, IsSingle = _isSingle };
                switch (_kind)
                {
                    case FieldKind.Number:
                        if (_isFloat)
                        {
                            shape.Distinct = _floats.Count;
                            shape.FloatMin = _floatMin;
                            shape.FloatMax = _floatMax;
                        }
                        else
                        {
                            shape.Distinct = _ints.Count;
                            shape.IntMin = _intMin;
                            shape.IntMax = _intMax;
                        }

                        break;

                    case FieldKind.Count:
                        // The value itself is never copied into the shape: how many blocks had it set and how many different values there were.
                        shape.Distinct = _isFloat ? _floats.Count : _ints.Count;
                        break;

                    case FieldKind.Alias:
                        shape.Distinct = _aliases.Count;
                        shape.Aliases.AddRange(_aliases.Take(Limits.AliasesPerField));
                        break;

                    case FieldKind.Bytes:
                        shape.LengthMin = _lengthMin == int.MaxValue ? 0 : _lengthMin;
                        shape.LengthMax = _lengthMax;
                        break;
                }

                return shape;
            }
        }

        #endregion
    }
}
