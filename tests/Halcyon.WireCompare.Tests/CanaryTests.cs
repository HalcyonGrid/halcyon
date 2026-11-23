using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Halcyon.WireCompare.Show;
using Halcyon.WireCompare.Signature;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The canary (ADR 0041, "Security and privacy" point 3; brief 51 stage 1). A synthetic capture seeded with secrets and other people's data is reduced, and neither the signature nor the
    /// <c>show</c> output may hold any of it, in any encoding. The comparer's report joins this test in stage B. A checker that cannot see a leak proves nothing, so the checker is itself
    /// tested against deliberately leaking text (<see cref="The_checker_finds_each_kind_of_leak"/>).
    /// </summary>
    [TestFixture]
    public class CanaryTests
    {
        private CanaryCapture _canary;
        private SignatureFile _signature;
        private string _text;
        private string _show;

        [OneTimeSetUp]
        public void BuildAndReduce()
        {
            _canary = new CanaryCapture();
            _signature = Reducer.Reduce(new MemoryStream(_canary.Bytes), new ReduceOptions { Scenario = "canary", Grid = "halcyon", Run = 1, HalcyonCommit = "abc1234" });
            _text = SignatureWriter.ToText(_signature);
            _show = ShowReport.Render(_signature);
        }

        /// <summary>Every way the canaries could be spelled out in <paramref name="text"/>. Empty when there is none.</summary>
        internal static List<string> Findings(string text, CanaryCapture c)
        {
            List<string> found = new List<string>();
            string lower = text.ToLowerInvariant();

            foreach (UUID u in c.Uuids)
            {
                string hyphen = u.ToString();
                string plain = hyphen.Replace("-", "");
                byte[] raw = u.GetBytes();
                string b64 = Convert.ToBase64String(raw);
                string b64url = b64.Replace('+', '-').Replace('/', '_').TrimEnd('=');
                string b64guid = Convert.ToBase64String(new Guid(hyphen).ToByteArray());
                foreach (string form in new[] { hyphen, plain, b64.TrimEnd('='), b64url, b64guid.TrimEnd('=') })
                {
                    bool caseInsensitive = form == hyphen || form == plain;
                    if (caseInsensitive ? lower.Contains(form.ToLowerInvariant()) : text.Contains(form))
                        found.Add("uuid " + hyphen + " as " + form);
                }

                if (IndexOf(Encoding.Latin1.GetBytes(text), raw) >= 0)
                    found.Add("uuid " + hyphen + " as raw bytes");
            }

            foreach (string t in c.Texts)
            {
                if (text.Contains(t, StringComparison.Ordinal))
                    found.Add("text " + t);
                if (text.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes(t)).TrimEnd('='), StringComparison.Ordinal))
                    found.Add("base64 of " + t);
            }

            foreach (decimal n in c.Numbers)
            {
                string s = n.ToString(CultureInfo.InvariantCulture);
                if (Regex.IsMatch(text, "(?<![0-9.])" + Regex.Escape(s) + "(?![0-9])"))
                    found.Add("number " + s);
            }

            foreach (string ip in new[] { CanaryCapture.IpOne, CanaryCapture.IpTwo })
            {
                if (text.Contains(ip, StringComparison.Ordinal))
                    found.Add("address " + ip);
                byte[] octets = System.Net.IPAddress.Parse(ip).GetAddressBytes();
                if (IndexOf(Encoding.Latin1.GetBytes(text), octets) >= 0)
                    found.Add("address bytes " + ip);
            }

            foreach (string endpoint in new[] { SessionBuilder.ViewerAddress, SessionBuilder.RegionOne, SessionBuilder.RegionTwo })
            {
                if (text.Contains(endpoint, StringComparison.Ordinal))
                    found.Add("endpoint " + endpoint);
            }

            foreach (float position in c.OtherPositions)
            {
                for (int decimals = 2; decimals <= 7; decimals++)
                {
                    string rounded = position.ToString("F" + decimals, CultureInfo.InvariantCulture);
                    double scale = Math.Pow(10, decimals);
                    string truncated = (Math.Truncate((double)position * scale) / scale).ToString("F" + decimals, CultureInfo.InvariantCulture);
                    foreach (string s in new[] { rounded, truncated })
                    {
                        Match m = Regex.Match(text, "(?<![0-9])" + Regex.Escape(s) + "(?![0-9])");
                        if (m.Success)
                            found.Add("position " + s + " in ..." + text.Substring(Math.Max(0, m.Index - 160), Math.Min(text.Length - Math.Max(0, m.Index - 160), 200)));
                    }
                }
            }

            return found.Distinct().ToList();
        }

        private static int IndexOf(byte[] haystack, byte[] needle)
        {
            return haystack.AsSpan().IndexOf(needle);
        }

        [Test]
        public void The_capture_holds_one_packet_of_every_message_class()
        {
            int all = Enum.GetValues<PacketType>().Length - 1;
            TestContext.Out.WriteLine("canary capture: " + _canary.Built + " message classes built, " + _canary.Skipped + " skipped: " + string.Join(", ", _canary.SkippedNames));
            Assert.That(_canary.Built + _canary.Skipped, Is.EqualTo(all));
            Assert.That(_canary.Skipped, Is.LessThanOrEqualTo(all / 50), "too many message classes could not be built: " + string.Join(", ", _canary.SkippedNames));
            Assert.That(_signature.Header.Packets, Is.GreaterThanOrEqualTo(_canary.Built));
        }

        [Test]
        public void The_signature_holds_none_of_it()
        {
            Assert.That(Findings(_text, _canary), Is.Empty);
        }

        [Test]
        public void The_show_output_holds_none_of_it()
        {
            Assert.That(Findings(_show, _canary), Is.Empty);
        }

        [Test]
        public void The_signature_is_plain_ascii()
        {
            Assert.That(_text.All(c => c < 128), Is.True);
            Assert.That(_show.All(c => c < 128), Is.True);
        }

        [Test]
        public void Every_line_survives_the_writers_own_closed_schema_check_and_reads_back()
        {
            SignatureFile back = SignatureReader.Read(new StringReader(_text));
            Assert.That(back.Records.Count, Is.EqualTo(_signature.Records.Count));
            Assert.That(SignatureWriter.ToText(back), Is.EqualTo(_text));
        }

        [Test]
        public void The_marker_on_the_marker_channel_is_there_and_the_same_text_elsewhere_is_not()
        {
            Assert.That(_text, Does.Contain("canary-on-7041"));
            Assert.That(_text, Does.Not.Contain("canary-on-0"));
            Assert.That(_text, Does.Not.Contain("canary-on-7042"));
            Assert.That(_signature.Records.OfType<MarkerRecord>().Select(m => m.Name), Is.EqualTo(new[] { "canary-on-7041" }));
        }

        [Test]
        public void The_own_avatars_position_is_the_one_position_written()
        {
            PacketRecord own = _signature.Records.OfType<PacketRecord>().Single(p => p.Own != null);
            Assert.That(own.Own.Position, Is.EqualTo(new[] { 131.25f, 77.5f, 24.125f }));
            Assert.That(_text, Does.Contain("131.25"));
        }

        [Test]
        public void The_roles_of_the_agent_and_the_session_are_aliases()
        {
            Assert.That(_text, Does.Contain("\"self\""));
            Assert.That(_text, Does.Contain("\"session\""));
            Assert.That(_text, Does.Contain("\"region-1\""));
        }

        [Test]
        public void The_checker_finds_each_kind_of_leak()
        {
            // The canary is only worth anything if it can fail. Each leak below is spliced into otherwise clean text.
            Assert.That(Findings(_text, _canary), Is.Empty, "the clean text has no findings");
            UUID id = _canary.OtherAvatar;
            string hyphen = id.ToString();
            string b64 = Convert.ToBase64String(id.GetBytes()).TrimEnd('=');
            Dictionary<string, string> leaks = new Dictionary<string, string>
            {
                ["hyphenated uuid"] = hyphen,
                ["upper-case uuid"] = hyphen.ToUpperInvariant(),
                ["plain uuid"] = hyphen.Replace("-", ""),
                ["base64 uuid"] = b64,
                ["dotted address"] = CanaryCapture.IpOne,
                ["address as a number"] = ((decimal)(uint)(203 | 0 << 8 | 113 << 16 | 77 << 24)).ToString(CultureInfo.InvariantCulture),
                ["circuit code"] = CanaryCapture.CircuitCode.ToString(CultureInfo.InvariantCulture),
                ["port"] = CanaryCapture.SimPort.ToString(CultureInfo.InvariantCulture),
                ["region handle"] = CanaryCapture.RegionHandle.ToString(CultureInfo.InvariantCulture),
                ["chat text"] = _canary.Texts.First(t => t.Contains("CHATLINE")),
                ["name"] = _canary.Texts.First(t => t.Contains("FIRSTNAME")),
                ["capability"] = "SEEDCAPABILITYSECRET",
                ["another person's position, rounded"] = "123.46",
                ["another person's position, truncated"] = "78.9012",
                ["endpoint"] = SessionBuilder.RegionOne,
            };
            foreach (var leak in leaks)
            {
                bool number = leak.Key is "address as a number" or "circuit code" or "port" or "region handle";
                string tampered = _text + "\n{\"k\":\"pkt\",\"x\":" + (number ? leak.Value : "\"" + leak.Value + "\"") + "}\n";
                Assert.That(Findings(tampered, _canary), Is.Not.Empty, leak.Key + " must be found");
            }

            // Raw bytes: the sixteen bytes of an id spliced in as Latin-1 text.
            string raw = new string(id.GetBytes().Select(b => (char)b).ToArray());
            Assert.That(Findings(_text + raw, _canary), Is.Not.Empty, "raw bytes");
        }

        [Test]
        public void Every_sensitive_field_of_every_message_is_denied_aliased_or_length_only()
        {
            Regex sensitive = new Regex(CanaryCapture.DeniedFieldPattern);
            Regex vectorish = new Regex("^(Vector3|Vector3d|Vector4|Quaternion)$");
            List<string> wrong = new List<string>();
            foreach (Type packet in typeof(Packet).Assembly.GetTypes().Where(t => typeof(Packet).IsAssignableFrom(t) && !t.IsAbstract))
            {
                foreach (Type block in packet.GetNestedTypes())
                {
                    foreach (FieldInfo field in block.GetFields(BindingFlags.Public | BindingFlags.Instance))
                    {
                        FieldKind kind = FieldPolicy.KindOf(field);
                        string where = packet.Name + "." + block.Name + "." + field.Name + " (" + field.FieldType.Name + ")";
                        if (field.FieldType == typeof(byte[]) && kind != FieldKind.Bytes)
                            wrong.Add(where + " bytes written as " + kind);
                        if (field.FieldType == typeof(UUID) && kind != FieldKind.Alias)
                            wrong.Add(where + " id written as " + kind);
                        if (vectorish.IsMatch(field.FieldType.Name) && kind != FieldKind.Opaque)
                            wrong.Add(where + " vector written as " + kind);
                        if (sensitive.IsMatch(field.Name) && field.FieldType != typeof(UUID) && field.FieldType != typeof(byte[]) && kind == FieldKind.Number)
                            wrong.Add(where + " sensitive number kept");
                    }
                }
            }

            Assert.That(wrong, Is.Empty, string.Join("\n", wrong.Take(20)));
        }

        [Test]
        public void Every_field_type_in_the_message_classes_is_one_the_policy_knows()
        {
            // A new LibreMetaverse release that adds a field type is noticed here, before the reducer meets it.
            HashSet<Type> known = new HashSet<Type>
            {
                typeof(UUID), typeof(byte[]), typeof(bool), typeof(byte), typeof(sbyte), typeof(short), typeof(ushort), typeof(int), typeof(uint),
                typeof(long), typeof(ulong), typeof(float), typeof(double), typeof(Vector3), typeof(Vector3d), typeof(Vector4), typeof(Quaternion),
            };
            HashSet<Type> seen = new HashSet<Type>();
            foreach (Type packet in typeof(Packet).Assembly.GetTypes().Where(t => typeof(Packet).IsAssignableFrom(t) && !t.IsAbstract))
                foreach (Type block in packet.GetNestedTypes())
                    foreach (FieldInfo field in block.GetFields(BindingFlags.Public | BindingFlags.Instance))
                        seen.Add(field.FieldType);
            Assert.That(seen.Except(known), Is.Empty);
        }

        [Test]
        public void The_denylist_holds_what_the_brief_names()
        {
            foreach (string name in new[] { "Code", "CircuitCode", "ViewerCircuitCode", "IP", "Port", "SimIP", "SimPort", "ViewerIP", "TargetIP", "PublicIP", "SpaceIP", "RPCServerIP", "ExternalRegionIP", "InternalRegionIP", "SimulatorIP", "TargetPort" })
                Assert.That(FieldPolicy.IsDenied(name), Is.True, name);
            foreach (string name in new[] { "ControlFlags", "Far", "Sequence", "Message", "ID", "Flags", "UpdateFlags", "TimeDilation" })
                Assert.That(FieldPolicy.IsDenied(name), Is.False, name);
        }
    }
}
