using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Halcyon.WireCompare.Signature;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// Numbers are default-deny: a value is written only for a (message, block, field) on the reviewed allowlist. These tests hold that list: a golden file of every pair whose value is written (so that a new entry, or a
    /// LibreMetaverse release that renames or adds a field, is a change somebody has to read), the allowlist's own consistency, and a mutant for each denylist entry the reviewer showed the old tests did not need.
    /// </summary>
    [TestFixture]
    public class NumberPolicyTests
    {
        private static string GoldenPath([CallerFilePath] string thisFile = "")
        {
            return Path.Combine(Path.GetDirectoryName(thisFile), "Golden", "numbers-written.txt");
        }

        internal static IEnumerable<(Type packet, string message)> Messages()
        {
            return typeof(Packet).Assembly.GetTypes().Where(t => typeof(Packet).IsAssignableFrom(t) && !t.IsAbstract).OrderBy(t => t.Name, StringComparer.Ordinal).Select(t => (t, FieldPolicy.MessageName(t)));
        }

        /// <summary>Every (message, block, field, type) in the LibreMetaverse message classes, by reflection.</summary>
        internal static IEnumerable<(string message, string block, FieldInfo field)> AllFields()
        {
            foreach ((Type packet, string message) in Messages())
            {
                foreach (FieldInfo blockField in packet.GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    Type blockType = blockField.FieldType.IsArray ? blockField.FieldType.GetElementType() : blockField.FieldType;
                    foreach (FieldInfo f in blockType.GetFields(BindingFlags.Public | BindingFlags.Instance))
                        yield return (message, blockField.Name, f);
                }
            }
        }

        /// <summary>The field an object entry number is read from: <c>Data[4]</c> is a byte of the field <c>Data</c>.</summary>
        internal static string BaseField(string field)
        {
            int at = field.IndexOf('[', StringComparison.Ordinal);
            return at < 0 ? field : field.Substring(0, at);
        }

        /// <summary>The text of the golden file as the code computes it.</summary>
        internal static string Computed()
        {
            StringBuilder b = new StringBuilder();
            b.Append("# Every (message, block, field) whose number is written as a value (min and max) in a signature, with its type: the reviewed allowlist as the walker applies it.\n");
            b.Append("# Generated from the code by NumberPolicyTests (HALCYON_UPDATE_GOLDEN=1 rewrites it). A change here is a change of what a signature can say, and needs the owner's review.\n");
            b.Append("# LibreMetaverse ").Append(typeof(Packet).Assembly.GetName().Version).Append('\n');
            foreach (string line in AllFields().Where(x => FieldPolicy.KindOf(x.message, x.block, x.field, NumberPolicy.Default) == FieldKind.Number)
                .Select(x => x.message + "." + x.block + "." + x.field.Name + " " + x.field.FieldType.Name).OrderBy(x => x, StringComparer.Ordinal))
                b.Append(line).Append('\n');
            b.Append("# The per-object entries of the object messages (the o list: kind and flags), and the bytes read out of a byte field (Data[n]: the field itself is only a length)\n");
            foreach (AllowedNumber e in FieldPolicy.ObjectEntryNumbers)
            {
                FieldInfo f = AllFields().Single(x => x.message == e.Message && x.block == e.Block && x.field.Name == BaseField(e.Field)).field;
                b.Append("object-entry ").Append(e.Key).Append(' ').Append(f.FieldType.Name).Append(e.Field.Contains('[') ? " (one byte)" : string.Empty).Append('\n');
            }

            return b.ToString();
        }

        [Test]
        public void The_numbers_that_are_written_are_the_golden_file()
        {
            string computed = Computed();
            if (Environment.GetEnvironmentVariable("HALCYON_UPDATE_GOLDEN") == "1")
            {
                Directory.CreateDirectory(Path.GetDirectoryName(GoldenPath()));
                File.WriteAllText(GoldenPath(), computed, new UTF8Encoding(false));
            }

            Assert.That(File.Exists(GoldenPath()), Is.True, "the golden file is committed next to the tests");
            Assert.That(computed, Is.EqualTo(File.ReadAllText(GoldenPath())), "the set of numbers a signature writes changed: review it, then HALCYON_UPDATE_GOLDEN=1");
        }

        [Test]
        public void Every_allowlist_entry_names_a_real_numeric_field_once_and_says_why()
        {
            List<(string message, string block, FieldInfo field)> all = AllFields().ToList();
            foreach (AllowedNumber e in FieldPolicy.Allowlist.Concat(FieldPolicy.ObjectEntryNumbers))
            {
                FieldInfo f = all.Where(x => x.message == e.Message && x.block == e.Block && x.field.Name == BaseField(e.Field)).Select(x => x.field).SingleOrDefault();
                Assert.That(f, Is.Not.Null, e.Key + " is not a field of LibreMetaverse's messages");
                if (e.Field.Contains('['))
                    Assert.That(f.FieldType, Is.EqualTo(typeof(byte[])), e.Key + " is a byte read out of a byte field");
                else
                    Assert.That(FieldPolicy.IsNumeric(f.FieldType), Is.True, e.Key + " is not a number");
                Assert.That(FieldPolicy.IsDenied(BaseField(e.Field)), Is.False, e.Key + " is on the allowlist and its name is denied");
                Assert.That(e.Why, Has.Length.GreaterThan(8), e.Key);
            }

            Assert.That(FieldPolicy.Allowlist.Select(e => e.Key), Is.Unique);
            Assert.That(FieldPolicy.ObjectEntryNumbers.Select(e => e.Key), Is.Unique);
        }

        [Test]
        public void Nothing_else_opens_a_number_the_type_and_the_name_do_not()
        {
            // The 64-bit fields (ID, Flags, Size and Version are generic names, so no name rule can catch them) and every field that is not on the allowlist are never written as a value.
            List<string> open = new List<string>();
            foreach ((string message, string block, FieldInfo f) in AllFields())
            {
                if (!FieldPolicy.IsNumeric(f.FieldType) || FieldPolicy.IsRegionHandle(f))
                    continue;
                FieldKind kind = FieldPolicy.KindOf(message, block, f, NumberPolicy.Default);
                bool allowed = FieldPolicy.Allowlist.Any(e => e.Message == message && e.Block == block && e.Field == f.Name);
                if (kind == FieldKind.Number && !allowed)
                    open.Add(message + "." + block + "." + f.Name);
                if (kind == FieldKind.Number && (f.FieldType == typeof(ulong) || f.FieldType == typeof(long)))
                    open.Add(message + "." + block + "." + f.Name + " is 64 bits");
            }

            Assert.That(open, Is.Empty);
        }

        [Test]
        public void An_allowlist_entry_does_not_open_a_denied_name()
        {
            NumberPolicy mutant = new NumberPolicy(FieldPolicy.Allowlist.Append(new AllowedNumber("MapBlockRequest", "PositionData", "MinX", "a mistake")), FieldPolicy.IsDenied);
            Assert.That(mutant.WritesValue("MapBlockRequest", "PositionData", "MinX"), Is.False, "belt and braces: the denylist wins");
        }

        [Test]
        public void The_allowlist_is_small_enough_to_review()
        {
            Assert.That(FieldPolicy.Allowlist.Count, Is.LessThan(80), "an allowlist that grows past a page is no longer reviewed");
            Assert.That(FieldPolicy.Allowlist.Count, Is.EqualTo(37), "the allowlist is 37 entries since the second review's re-review took the viewer's statistics and the texture packet number off it: a change is the owner's say");
        }
    }
}
