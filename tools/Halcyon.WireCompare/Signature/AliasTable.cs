using System;
using System.Collections.Generic;
using System.Globalization;
using LibreMetaverse;

namespace Halcyon.WireCompare.Signature
{
    /// <summary>
    /// Every id the reducer meets becomes an alias: a role where the role is known (<c>self</c>, <c>session</c>, <c>secure-session</c>, <c>region-N</c>), an ordinal otherwise
    /// (<c>u&lt;n&gt;</c> for an id, <c>o&lt;n&gt;</c> for an object's local id, in order of first appearance), or the name of a public constant (<see cref="PublicConstants"/>). The id itself is only ever a
    /// dictionary key here and is never stored in anything that is written.
    /// </summary>
    /// <remarks>
    /// Names are fixed when the whole capture has been read (<see cref="Resolve"/>), so a role learned late still names an id seen early. The table is bounded: past
    /// <c>maxSlots</c> distinct ids every new one shares the alias <c>u0</c>, so a capture crafted to hold millions of ids cannot grow it without limit.
    /// </remarks>
    internal sealed class AliasTable
    {
        private enum SlotKind
        {
            Uuid,
            Local,
            Region,
        }

        private sealed class Slot
        {
            public SlotKind Kind;
            public string Role;
            public AliasRef Reference;
        }

        private readonly int _maxSlots;
        private readonly List<Slot> _slots = new List<Slot>();
        private readonly Dictionary<UUID, Slot> _uuids = new Dictionary<UUID, Slot>();
        // A local id is keyed by its circuit, that circuit's generation and the number: forgetting every local of a circuit is one increment (a hostile capture of many locals and many
        // arrivals cannot make a scan per arrival), and the entries of an older generation are never found again. They are bounded by the slots, which are bounded by maxSlots.
        private readonly Dictionary<(int circuit, int generation, uint local), Slot> _locals = new Dictionary<(int, int, uint), Slot>();
        private readonly Dictionary<int, int> _generations = new Dictionary<int, int>();
        private readonly Dictionary<ulong, Slot> _handles = new Dictionary<ulong, Slot>();
        private readonly Dictionary<string, AliasRef> _constants = new Dictionary<string, AliasRef>(StringComparer.Ordinal);
        private readonly AliasRef _overflow = new AliasRef { Slot = -1, Name = "u0" };
        private bool _resolved;

        public AliasTable(int maxSlots)
        {
            _maxSlots = maxSlots;
        }

        /// <summary>The alias of an id: a public constant's name when it is one, else the id's slot.</summary>
        public AliasRef Alias(UUID id)
        {
            string constant = PublicConstants.NameOf(id);
            if (constant != null)
                return Constant(constant);
            if (_uuids.TryGetValue(id, out Slot slot))
                return slot.Reference;
            slot = NewSlot(SlotKind.Uuid);
            if (slot == null)
                return _overflow;
            _uuids[id] = slot;
            return slot.Reference;
        }

        /// <summary>The alias of an object's local id on a circuit.</summary>
        public AliasRef LocalAlias(int circuit, uint localId)
        {
            (int, int, uint) key = (circuit, Generation(circuit), localId);
            if (_locals.TryGetValue(key, out Slot slot))
                return slot.Reference;
            slot = NewSlot(SlotKind.Local);
            if (slot == null)
                return _overflow;
            _locals[key] = slot;
            return slot.Reference;
        }

        /// <summary>The alias of a region, from the 64-bit handle the messages carry.</summary>
        public AliasRef RegionAlias(ulong handle)
        {
            if (_handles.TryGetValue(handle, out Slot slot))
                return slot.Reference;
            slot = NewSlot(SlotKind.Region);
            if (slot == null)
                return _overflow;
            _handles[handle] = slot;
            return slot.Reference;
        }

        /// <summary>Gives an id a role (the first id given a role keeps it: a second, different id stays an ordinal).</summary>
        public void SetRole(UUID id, string role)
        {
            if (id == UUID.Zero)
                return;
            AliasRef reference = Alias(id);
            if (reference.Slot < 0)
                return;
            Slot slot = _slots[reference.Slot];
            slot.Role ??= role;
        }

        /// <summary>Forgets one local id on a circuit: a later use of the same number is a new object (a region reuses its local ids), so it gets a new alias and not the old one's role.</summary>
        public void ForgetLocal(int circuit, uint localId)
        {
            _locals.Remove((circuit, Generation(circuit), localId));
        }

        private int Generation(int circuit)
        {
            return _generations.TryGetValue(circuit, out int generation) ? generation : 0;
        }

        /// <summary>Forgets every local id of a circuit: the region it spoke for is gone or is a new one. One increment, whatever the table holds.</summary>
        public void ForgetLocals(int circuit)
        {
            _generations[circuit] = Generation(circuit) + 1;
        }

        /// <summary>Marks a local id on a circuit as the owner's own avatar.</summary>
        public void SetSelfLocal(int circuit, uint localId)
        {
            AliasRef reference = LocalAlias(circuit, localId);
            if (reference.Slot >= 0)
                _slots[reference.Slot].Role ??= "self";
        }

        private AliasRef Constant(string name)
        {
            if (!_constants.TryGetValue(name, out AliasRef reference))
            {
                reference = new AliasRef { Slot = -1, Name = name };
                _constants[name] = reference;
            }

            return reference;
        }

        private Slot NewSlot(SlotKind kind)
        {
            if (_slots.Count >= _maxSlots)
                return null;
            Slot slot = new Slot { Kind = kind };
            slot.Reference = new AliasRef { Slot = _slots.Count };
            if (_adopted != null)
            {
                // The second read of a capture: the slot is the same one the first read made, and its name is already final.
                if (_slots.Count >= _adopted._slots.Count || _adopted._slots[_slots.Count].Kind != kind)
                    throw new InvalidOperationException("The two reads of the capture disagree (the file changed while it was reduced).");
                slot.Reference.Name = _adopted._slots[_slots.Count].Reference.Name;
            }

            _slots.Add(slot);
            return slot;
        }

        private AliasTable _adopted;

        /// <summary>
        /// For the second read of a capture: every slot, as it is made, takes the name the same slot had at the end of the first read, so a record can be written as soon as it is made even though a role
        /// (the owner's own id, learned from a later packet) names an id seen early.
        /// </summary>
        public void AdoptNames(AliasTable resolved)
        {
            _adopted = resolved;
            _resolved = true;
        }

        /// <summary>True when both tables made the same number of slots (a check that two reads of a capture agree).</summary>
        public bool SameShapeAs(AliasTable other)
        {
            return _slots.Count == other._slots.Count;
        }

        /// <summary>Fixes every name: roles first, then ordinals in order of first appearance.</summary>
        public void Resolve()
        {
            if (_resolved)
                return;
            _resolved = true;
            int uuid = 0;
            int local = 0;
            int region = 0;
            foreach (Slot slot in _slots)
            {
                if (slot.Role != null)
                {
                    slot.Reference.Name = slot.Role;
                    continue;
                }

                switch (slot.Kind)
                {
                    case SlotKind.Uuid:
                        slot.Reference.Name = "u" + (++uuid).ToString(CultureInfo.InvariantCulture);
                        break;
                    case SlotKind.Local:
                        slot.Reference.Name = "o" + (++local).ToString(CultureInfo.InvariantCulture);
                        break;
                    default:
                        slot.Reference.Name = "region-" + (++region).ToString(CultureInfo.InvariantCulture);
                        break;
                }
            }
        }
    }
}
