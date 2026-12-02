using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.WireCompare.Signature;
using LibreMetaverse.Packets;

namespace Halcyon.WireCompare.Compare
{
    /// <summary>
    /// The names a report may print, apart from the labels a signature's header holds: the names of LibreMetaverse's message classes, of their blocks and fields, and of the viewer's built-in animations.
    /// A signature file is untrusted input, and its slot patterns still allow any identifier as a message name, so a name outside these sets is never printed: it is counted as "unrecognised".
    /// </summary>
    internal sealed class Vocabulary
    {
        public const string Unrecognised = "(unrecognised)";

        private readonly Func<string, bool> _message;
        private readonly Func<string, bool> _block;
        private readonly Func<string, bool> _field;
        private readonly Func<string, bool> _animation;
        private readonly Func<string, string, string, string> _pair;

        /// <param name="pair">The shared key of a block and field of one message (<c>Block.Field</c>), or null when the message's class has no such pair; when it is not given, any known block with any known field is a pair.</param>
        public Vocabulary(Func<string, bool> message, Func<string, bool> block, Func<string, bool> field, Func<string, bool> animation, Func<string, string, string, string> pair = null)
        {
            _message = message;
            _block = block;
            _field = field;
            _animation = animation;
            _pair = pair;
        }

        public static Vocabulary Default { get; } = Build();

        /// <summary>A vocabulary that lets every name through. Only the mutant test uses it: it is what a comparer that printed what the file says would be.</summary>
        internal static Vocabulary Open { get; } = new Vocabulary(_ => true, _ => true, _ => true, _ => true);

        public string Message(string name)
        {
            return name == "?" || _message(name) ? name : Unrecognised;
        }

        /// <summary>
        /// The key <c>Block.Field</c> of a block and a field of one message, as one string shared by every message that has the pair, or null when the message's class has no such block and field. A signature is
        /// untrusted input, and the names alone would let any of the library's blocks stand with any of its fields in any message: the comparer keeps a record of each key it accepts, so it accepts the pairs
        /// the message really has and no others.
        /// </summary>
        public string Pair(string message, string block, string field)
        {
            if (_pair != null)
                return _pair(message, block, field);
            return _block(block) && _field(field) ? block + "." + field : null;
        }

        public bool IsBlock(string name)
        {
            return _block(name);
        }

        public bool IsField(string name)
        {
            return _field(name);
        }

        /// <summary>An alias for a built-in animation (<c>anim:WALK</c>) as its name (<c>WALK</c>), or null when it is not one of the viewer's.</summary>
        public string Animation(string alias)
        {
            if (alias == null || !alias.StartsWith("anim:", StringComparison.Ordinal))
                return null;
            string name = alias.Substring(5);
            return _animation(name) ? name : null;
        }

        private static Vocabulary Build()
        {
            HashSet<string> messages = new HashSet<string>(Enum.GetNames<PacketType>().Where(n => n != "Default"), StringComparer.Ordinal);
            HashSet<string> blocks = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> fields = new HashSet<string>(StringComparer.Ordinal);
            Dictionary<string, string> interned = new Dictionary<string, string>(StringComparer.Ordinal);
            Dictionary<string, Dictionary<string, Dictionary<string, string>>> pairs = new Dictionary<string, Dictionary<string, Dictionary<string, string>>>(StringComparer.Ordinal);
            foreach (Type packet in typeof(Packet).Assembly.GetTypes().Where(t => typeof(Packet).IsAssignableFrom(t) && !t.IsAbstract))
            {
                string message = packet.Name.EndsWith("Packet", StringComparison.Ordinal) ? packet.Name[..^"Packet".Length] : packet.Name;
                if (!pairs.TryGetValue(message, out Dictionary<string, Dictionary<string, string>> ofMessage))
                    pairs[message] = ofMessage = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
                foreach (FieldInfo blockField in packet.GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    blocks.Add(blockField.Name);
                    Type blockType = blockField.FieldType.IsArray ? blockField.FieldType.GetElementType() : blockField.FieldType;
                    if (!ofMessage.TryGetValue(blockField.Name, out Dictionary<string, string> ofBlock))
                        ofMessage[blockField.Name] = ofBlock = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (FieldInfo f in blockType.GetFields(BindingFlags.Public | BindingFlags.Instance))
                    {
                        fields.Add(f.Name);
                        string key = blockField.Name + "." + f.Name;
                        if (!interned.TryGetValue(key, out string shared))
                            interned[key] = shared = key;
                        ofBlock[f.Name] = shared;
                    }
                }
            }

            string Pair(string message, string block, string field)
            {
                return pairs.TryGetValue(message, out Dictionary<string, Dictionary<string, string>> ofMessage) && ofMessage.TryGetValue(block, out Dictionary<string, string> ofBlock) && ofBlock.TryGetValue(field, out string key) ? key : null;
            }

            return new Vocabulary(messages.Contains, blocks.Contains, fields.Contains, PublicConstants.Animations.ContainsKey, Pair);
        }
    }
}
