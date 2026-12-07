using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using NUnit.Framework;
using ProtoBuf;
using ProtoBuf.Meta;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>
    /// The bytes protobuf-net writes and what it makes of bytes, for every protobuf contract in the code base (D1 part 4): Thoosa's stored objects, the script state, the interregion messages, the avatar and physics
    /// records. ADR 0047 counts them as wire formats (a 10.0.x region reads what a 10.1 region writes and the reverse) and AGENTS.md rule 5 as stored formats. For each contract: the object as its constructor
    /// leaves it (null references), with every reference member empty, and with every member set (values made by <see cref="Filler"/>, the same every run), each written by the library's reflection model and again after
    /// <c>CompileInPlace</c> (the simulator compiles the contracts it serialises most), read back and dumped, and written again; and what an empty message and a message with a field the contract does not know make
    /// of the reader. Golden/protobuf/.
    /// </summary>
    [TestFixture]
    public class ProtobufGoldenTests
    {
        private static readonly object s_lock = new object();
        private static List<Type> s_contracts;

        public static IEnumerable<string> Contracts()
        {
            return FindContracts().Select(t => Name(t));
        }

        private static string Name(Type type)
        {
            return type.FullName.Replace('+', '.');
        }

        private static List<Type> FindContracts()
        {
            lock (s_lock)
            {
                if (s_contracts != null)
                {
                    return s_contracts;
                }

                // load the assemblies of the code base, and run the framework's module initializer (the surrogates for the library's vectors)
                RuntimeHelpers.RunModuleConstructor(typeof(Halcyon.Framework.Util).Module.ModuleHandle);
                foreach (string name in new[] { "Halcyon.Framework", "Halcyon.Region", "Halcyon.Phlox", "Halcyon.Physics", "Halcyon.Scripting", "Chattel" })
                {
                    Assembly.Load(name);
                }
                GC.KeepAlive(new[] { typeof(Halcyon.Region.Framework.Scenes.Scene), typeof(Halcyon.Phlox.Serialization.SerializedScript) });

                List<Type> found = new List<Type>();
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name.StartsWith("Halcyon.", StringComparison.Ordinal) && !a.GetName().Name.EndsWith(".Tests", StringComparison.Ordinal)
                    || a.GetName().Name.StartsWith("Chattel", StringComparison.Ordinal)))
                {
                    Type[] types;
                    try
                    {
                        types = assembly.GetTypes();
                    }
                    catch (ReflectionTypeLoadException e)
                    {
                        types = e.Types.Where(t => t != null).ToArray();
                    }
                    foreach (Type type in types)
                    {
                        if (type.IsDefined(typeof(ProtoContractAttribute), false) && !type.IsAbstract && !type.ContainsGenericParameters)
                        {
                            found.Add(type);
                        }
                    }
                }
                s_contracts = found.OrderBy(t => Name(t), StringComparer.Ordinal).ToList();
                return s_contracts;
            }
        }

        private static IEnumerable<MemberInfo> ProtoMembers(Type type)
        {
            List<(int Number, MemberInfo Member)> found = new List<(int, MemberInfo)>();
            const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (Type level = type; level != null && level != typeof(object); level = level.BaseType)
            {
                foreach (MemberInfo member in level.GetFields(all).Cast<MemberInfo>().Concat(level.GetProperties(all)))
                {
                    ProtoMemberAttribute attribute = member.GetCustomAttribute<ProtoMemberAttribute>(false);
                    if (attribute != null)
                    {
                        found.Add((attribute.Tag, member));
                    }
                }
            }
            if (found.Count == 0)
            {
                // an implicit-fields contract: its public members
                return Filler.PublicMembers(type);
            }
            return found.OrderBy(f => f.Number).Select(f => f.Member).Where(m => !(m is PropertyInfo p) || (p.CanRead && p.CanWrite)).ToList();
        }

        private static object Instance(Type type, FillMode mode)
        {
            if (mode == FillMode.Null)
            {
                return type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null) != null
                    ? Activator.CreateInstance(type, true)
                    : RuntimeHelpers.GetUninitializedObject(type);
            }
            // each type starts the counter at the same place, so one contract's values do not depend on another
            return new Filler(mode, ProtoMembers).Make(type);
        }

        private static byte[] Write(RuntimeTypeModel model, object value)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                model.Serialize(stream, value);
                return stream.ToArray();
            }
        }

        private static object Read(RuntimeTypeModel model, Type type, byte[] bytes)
        {
            using (MemoryStream stream = new MemoryStream(bytes))
            {
                return model.Deserialize(stream, null, type);
            }
        }

        private static string Hex(byte[] bytes)
        {
            return "byte[" + bytes.Length + "]\n" + ObjectDump.Hex(bytes, bytes.Length);
        }

        [Test]
        public void TheContractsAreTheRecordedOnes()
        {
            StringBuilder text = new StringBuilder();
            foreach (Type type in FindContracts())
            {
                MetaType meta = RuntimeTypeModel.Default[type];
                text.Append(Name(type)).Append('\n');
                foreach (ValueMember member in meta.GetFields())
                {
                    text.Append("  ").Append(member.FieldNumber).Append(' ').Append(member.Name).Append(' ').Append(member.MemberType.Name).Append(member.IsRequired ? " required" : string.Empty)
                        .Append(member.DataFormat != DataFormat.Default ? " " + member.DataFormat : string.Empty).Append('\n');
                }
                foreach (SubType sub in meta.GetSubtypes())
                {
                    text.Append("  includes ").Append(sub.FieldNumber).Append(' ').Append(sub.DerivedType.Type.FullName).Append('\n');
                }
            }
            Golden.CheckText("protobuf/_contracts.txt", text.ToString());
        }

        [TestCaseSource(nameof(Contracts))]
        public void TheBytesOfAContractAreAsRecorded(string name)
        {
            Type type = FindContracts().First(t => Name(t) == name);
            RuntimeTypeModel model = RuntimeTypeModel.Default;
            StringBuilder text = new StringBuilder();
            text.Append(name).Append('\n');

            List<(string Variant, byte[] Bytes)> written = new List<(string, byte[])>();
            foreach (FillMode mode in new[] { FillMode.Null, FillMode.Empty, FillMode.Full })
            {
                text.Append("=== ").Append(mode).Append('\n');
                object value = Instance(type, mode);
                byte[] bytes = Write(model, value);
                written.Add((mode.ToString(), bytes));
                text.Append("written ").Append(Hex(bytes));
                text.Append("read back\n").Append(ObjectDump.Of(Read(model, type, bytes), ProtoMembers));
                text.Append("written again ").Append(Hex(Write(model, Read(model, type, bytes))));
            }

            text.Append("=== an empty message\n");
            object fromNothing = Read(model, type, new byte[0]);
            text.Append("read\n").Append(ObjectDump.Of(fromNothing, ProtoMembers));
            text.Append("written ").Append(Hex(Write(model, fromNothing)));

            byte[] full = written.First(w => w.Variant == "Full").Bytes;
            // a field number no contract has, as a later version of the contract may write: a varint, a length-delimited value, a fixed 32-bit and a fixed 64-bit value
            byte[] unknown = full.Concat(new byte[] { 0xf8, 0x93, 0x06, 0x2a, 0xc2, 0x93, 0x06, 0x03, 0x61, 0x62, 0x63, 0xcd, 0x93, 0x06, 1, 2, 3, 4, 0xc1, 0x93, 0x06, 1, 2, 3, 4, 5, 6, 7, 8 }).ToArray();
            text.Append("=== a full message with fields 99999 of every wire type added\n");
            text.Append(Try(() =>
            {
                object read = Read(model, type, unknown);
                return "read\n" + ObjectDump.Of(read, ProtoMembers) + "written " + Hex(Write(model, read));
            }));

            text.Append("=== a truncated full message\n");
            if (full.Length > 3)
            {
                byte[] cut = full.Take(full.Length - 2).ToArray();
                text.Append(Try(() => "read\n" + ObjectDump.Of(Read(model, type, cut), ProtoMembers)));
            }
            else
            {
                text.Append("(too short to cut)\n");
            }

            // the contracts the simulator compiles in place are written the same way
            try
            {
                model[type].CompileInPlace();
            }
            catch (Exception e)
            {
                text.Append("CompileInPlace: ").Append(e.GetType().FullName).Append('\n');
            }
            foreach ((string variant, byte[] bytes) in written)
            {
                object again = Instance(type, (FillMode)Enum.Parse(typeof(FillMode), variant));
                Assert.That(Write(model, again), Is.EqualTo(bytes), name + " " + variant + " is written differently after CompileInPlace");
                Assert.That(Write(model, Read(model, type, bytes)), Is.EqualTo(Write(RuntimeTypeModel.Default, Read(RuntimeTypeModel.Default, type, bytes))));
            }

            Golden.CheckText("protobuf/" + name + ".txt", text.ToString());
        }

        private static string Try(Func<string> action)
        {
            try
            {
                return action();
            }
            catch (Exception e)
            {
                return "EXCEPTION " + e.GetType().FullName + "\n";
            }
        }
    }
}
