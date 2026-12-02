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
            return Findings(text, c, IsWritten);
        }

        /// <summary>
        /// Whether the reviewed allowlist (the golden file) says the field's value is written. The seeded value of any other field must not appear in the signature in any form.
        /// </summary>
        internal static bool IsWritten(Seed seed)
        {
            return IsWritten(seed, NumberPolicy.Default);
        }

        internal static bool IsWritten(Seed seed, NumberPolicy policy)
        {
            return policy.WritesValue(seed.Message, seed.Block, seed.Field) || FieldPolicy.ObjectEntryNumbers.Any(e => e.Key == seed.Key);
        }

        internal static List<string> Findings(string text, CanaryCapture c, Func<Seed, bool> written)
        {
            List<string> found = new List<string>();
            string lower = text.ToLowerInvariant();
            byte[] latin = Encoding.Latin1.GetBytes(text);

            foreach (UUID u in c.Uuids)
            {
                string hyphen = u.ToString();
                string plain = hyphen.Replace("-", "");
                byte[] raw = u.GetBytes();
                string b64 = Convert.ToBase64String(raw);
                string b64url = b64.Replace('+', '-').Replace('/', '_').TrimEnd('=');
                string b64guid = Convert.ToBase64String(new Guid(hyphen).ToByteArray());
                foreach (string form in new[] { hyphen, plain, b64.TrimEnd('='), b64url, b64guid.TrimEnd('='), plain.Substring(0, 8) })
                {
                    bool caseInsensitive = form == hyphen || form == plain || form.Length == 8;
                    if (caseInsensitive ? lower.Contains(form.ToLowerInvariant()) : text.Contains(form))
                        found.Add("uuid " + hyphen + " as " + form);
                }

                if (IndexOf(Encoding.Latin1.GetBytes(text), raw) >= 0)
                    found.Add("uuid " + hyphen + " as raw bytes");
            }

            foreach (float v in c.ObjectDataFloats)
            {
                // The floats the canary put into the byte fields that hold another avatar's motion: raw (little and big endian) as well as spelled out.
                byte[] le = BitConverter.GetBytes(v);
                byte[] be = (byte[])le.Clone();
                Array.Reverse(be);
                if (IndexOf(latin, le) >= 0 || IndexOf(latin, be) >= 0)
                    found.Add("object data float " + v.ToString("R", CultureInfo.InvariantCulture) + " as raw bytes");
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

            foreach (Seed seed in c.Seeds)
            {
                if (!seed.IsWide || written(seed))
                    continue;
                found.AddRange(SeedFindings(text, latin, seed));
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

            foreach (float position in c.OtherPositions.Concat(c.OwnPositions).Concat(c.ViewerPositions).Concat(c.SeatOrigin))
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

        /// <summary>The forms in which one seeded value appears in the text, as findings.</summary>
        internal static List<string> SeedFindings(string text, byte[] latin, Seed seed)
        {
            List<string> found = new List<string>();
            foreach (string form in TextForms(seed))
            {
                if (Regex.IsMatch(text, "(?<![0-9A-Za-z.])" + Regex.Escape(form) + "(?![0-9A-Za-z])"))
                    found.Add("seed " + seed.Key + " as text " + form);
            }

            foreach (byte[] raw in RawForms(seed))
            {
                if (IndexOf(latin, raw) >= 0)
                    found.Add("seed " + seed.Key + " as raw bytes");
            }

            return found;
        }

        /// <summary>The ways a seeded value could be spelled in a text: decimal, the float's shortest and rounded forms, and hex of an integer (lower and upper case, as the number and as its little-endian bytes).</summary>
        internal static IEnumerable<string> TextForms(Seed seed)
        {
            List<string> forms = new List<string>();
            switch (seed.Value)
            {
                case float f:
                    forms.Add(f.ToString("R", CultureInfo.InvariantCulture));
                    forms.Add(((decimal)f).ToString(CultureInfo.InvariantCulture));
                    forms.Add(f.ToString("F4", CultureInfo.InvariantCulture));
                    forms.Add(f.ToString("F2", CultureInfo.InvariantCulture));
                    forms.Add(BitConverter.SingleToUInt32Bits(f).ToString(CultureInfo.InvariantCulture));
                    forms.AddRange(Hex(BitConverter.GetBytes(f)));
                    break;
                case double d:
                    forms.Add(d.ToString("R", CultureInfo.InvariantCulture));
                    forms.Add(d.ToString("F4", CultureInfo.InvariantCulture));
                    forms.Add(BitConverter.DoubleToUInt64Bits(d).ToString(CultureInfo.InvariantCulture));
                    forms.AddRange(Hex(BitConverter.GetBytes(d)));
                    break;
                default:
                    decimal n = Convert.ToDecimal(seed.Value, CultureInfo.InvariantCulture);
                    forms.Add(n.ToString(CultureInfo.InvariantCulture));
                    byte[] le = seed.Value switch
                    {
                        ushort v => BitConverter.GetBytes(v),
                        int v => BitConverter.GetBytes(v),
                        uint v => BitConverter.GetBytes(v),
                        long v => BitConverter.GetBytes(v),
                        ulong v => BitConverter.GetBytes(v),
                        _ => Array.Empty<byte>(),
                    };
                    if (le.Length >= 4)
                    {
                        forms.AddRange(Hex(le));
                        byte[] be = (byte[])le.Clone();
                        Array.Reverse(be);
                        forms.AddRange(Hex(be));
                        // The integer written as hex digits (0x3b9adbd9 and 3B9ADBD9).
                        forms.AddRange(Hex(be).Select(h => h.TrimStart('0')));
                    }

                    break;
            }

            return forms.Where(x => x.Length >= 5).Distinct();
        }

        private static IEnumerable<string> Hex(byte[] bytes)
        {
            string lower = Convert.ToHexString(bytes).ToLowerInvariant();
            yield return lower;
            yield return lower.ToUpperInvariant();
        }

        /// <summary>The raw bytes of a seeded value, little and big endian, for a value of four bytes or more.</summary>
        internal static IEnumerable<byte[]> RawForms(Seed seed)
        {
            byte[] le = seed.Value switch
            {
                int v => BitConverter.GetBytes(v),
                uint v => BitConverter.GetBytes(v),
                long v => BitConverter.GetBytes(v),
                ulong v => BitConverter.GetBytes(v),
                float v => BitConverter.GetBytes(v),
                double v => BitConverter.GetBytes(v),
                _ => Array.Empty<byte>(),
            };
            if (le.Length < 4)
                yield break;
            yield return le;
            byte[] be = (byte[])le.Clone();
            Array.Reverse(be);
            yield return be;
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
        public void A_share_safe_signature_of_the_canary_holds_none_of_it_either_and_drops_the_lengths_and_counts()
        {
            SignatureFile safe = Reducer.Reduce(new MemoryStream(_canary.Bytes), new ReduceOptions { Scenario = "canary", Grid = "halcyon", Run = 1, HalcyonCommit = "abc1234", ShareSafe = true, NoDate = true, TimeResolutionMs = 10 });
            string text = SignatureWriter.ToText(safe);
            Assert.That(Findings(text, _canary), Is.Empty);
            Assert.That(Findings(ShowReport.Render(safe), _canary), Is.Empty);
            Assert.That(text.Length, Is.LessThan(_text.Length));
            foreach (PacketRecord p in safe.Records.OfType<PacketRecord>().Where(p => p.Name is "LayerData" or "ParcelOverlay" or "RegionHandshake" or "CoarseLocationUpdate" or "OnlineNotification" or "ObjectUpdateCached"))
                Assert.That(p.Size, Is.Null, p.Name);
            Assert.That(SignatureReader.Read(new StringReader(text)).Header.ShareSafe, Is.True);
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
            Assert.That(own.Own.Position, Is.EqualTo(new[] { 0f, 0f, 0f }), "relative to the first own sample, which is itself");
            Assert.That(_text, Does.Contain("\"positions\":\"relative-per-circuit\""));
        }

        [Test]
        public void The_canary_holds_real_floats_in_the_byte_fields_that_carry_another_avatars_motion()
        {
            // Its other byte arrays are ASCII, so on their own they could not catch a reducer that started to decode ObjectUpdate.ObjectData or ObjectUpdateCompressed.Data of somebody else.
            Assert.That(_canary.ObjectDataFloats, Has.Count.GreaterThanOrEqualTo(24));
            Assert.That(_canary.ObjectDataFloats, Is.SubsetOf(_canary.OtherPositions));
            Assert.That(_signature.Records.OfType<PacketRecord>().Count(p => p.Name == "ObjectUpdateCompressed" && p.Shape.Any(b => b.Objects.Any(o => o.Kind == 47))), Is.GreaterThanOrEqualTo(1));
            Assert.That(Findings(_text, _canary), Is.Empty);
        }

        [Test]
        public void A_reducer_that_decoded_the_object_data_of_others_would_be_caught()
        {
            // The mutant: the same signature with a position decoded from those bytes written as the own avatar's is (a text splice, in each spelling the checker looks for).
            foreach (float v in _canary.ObjectDataFloats.Take(6))
            {
                Assert.That(Findings(_text + "\n{\"k\":\"pkt\",\"own\":{\"pos\":[" + v.ToString("R", CultureInfo.InvariantCulture) + ",0,0]}}\n", _canary), Is.Not.Empty, "spelled out: " + v);
                Assert.That(Findings(_text + "\n{\"k\":\"pkt\",\"own\":{\"pos\":[" + v.ToString("F2", CultureInfo.InvariantCulture) + ",0,0]}}\n", _canary), Is.Not.Empty, "rounded: " + v);
                Assert.That(Findings(_text + new string(BitConverter.GetBytes(v).Select(b => (char)b).ToArray()), _canary), Is.Not.Empty, "raw: " + v);
            }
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

        /// <summary>Where a number's value (<c>min</c> and <c>max</c>) is written in a signature, whatever the value is: every (message, block, field) that has them.</summary>
        internal static List<string> ValuesWrittenFor(string text)
        {
            List<string> keys = new List<string>();
            foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(line);
                if (doc.RootElement.GetProperty("k").GetString() != "pkt")
                    continue;
                string name = doc.RootElement.GetProperty("name").GetString();
                foreach (System.Text.Json.JsonProperty block in doc.RootElement.GetProperty("shape").EnumerateObject())
                {
                    if (!block.Value.TryGetProperty("f", out System.Text.Json.JsonElement fields))
                        continue;
                    foreach (System.Text.Json.JsonProperty field in fields.EnumerateObject())
                    {
                        if (field.Value.TryGetProperty("min", out _) || field.Value.TryGetProperty("max", out _))
                            keys.Add(name + "." + block.Name + "." + field.Name);
                    }
                }
            }

            return keys.Distinct().ToList();
        }

        [Test]
        public void A_number_has_its_value_written_only_where_the_reviewed_allowlist_says_so()
        {
            HashSet<string> written = new HashSet<string>(_canary.Seeds.Where(IsWritten).Select(s => s.Key));
            List<string> wrong = ValuesWrittenFor(_text).Where(k => !written.Contains(k)).ToList();
            Assert.That(wrong, Is.Empty, "min and max are written for fields that are not on the allowlist: " + string.Join(", ", wrong.Take(20)));
        }

        [Test]
        public void The_canary_seeds_every_numeric_field_of_every_message_it_builds()
        {
            int fields = 0;
            foreach (Type packet in typeof(Packet).Assembly.GetTypes().Where(t => typeof(Packet).IsAssignableFrom(t) && !t.IsAbstract))
            {
                string message = packet.Name.EndsWith("Packet", StringComparison.Ordinal) ? packet.Name.Substring(0, packet.Name.Length - 6) : packet.Name;
                if (!_canary.Seeds.Any(s => s.Message == message))
                    continue;
                foreach (FieldInfo blockField in packet.GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    Type blockType = blockField.FieldType.IsArray ? blockField.FieldType.GetElementType() : blockField.FieldType;
                    foreach (FieldInfo f in blockType.GetFields(BindingFlags.Public | BindingFlags.Instance))
                    {
                        if (f.FieldType == typeof(UUID) || f.FieldType == typeof(byte[]) || f.FieldType.Name.StartsWith("Vector", StringComparison.Ordinal) || f.FieldType == typeof(Quaternion))
                            continue;
                        fields++;
                        Assert.That(_canary.Seeds.Any(s => s.Message == message && s.Block == blockField.Name && s.Field == f.Name), Is.True, message + "." + blockField.Name + "." + f.Name + " was not seeded");
                    }
                }
            }

            Assert.That(fields, Is.GreaterThan(1000));
        }

        [Test]
        public void The_checker_finds_a_seeded_number_in_every_form_it_looks_for()
        {
            Seed wide32 = _canary.Seeds.First(x => x.FieldType == typeof(uint) && !IsWritten(x));
            Seed wide64 = _canary.Seeds.First(x => x.FieldType == typeof(ulong) && !IsWritten(x));
            Seed single = _canary.Seeds.First(x => x.FieldType == typeof(float) && !IsWritten(x));
            Seed dbl = _canary.Seeds.First(x => x.FieldType == typeof(double) && !IsWritten(x));
            uint v32 = (uint)wide32.Value;
            ulong v64 = (ulong)wide64.Value;
            Dictionary<string, string> leaks = new Dictionary<string, string>
            {
                ["a 32-bit value in decimal"] = v32.ToString(CultureInfo.InvariantCulture),
                ["a 32-bit value as hex"] = v32.ToString("x8", CultureInfo.InvariantCulture),
                ["a 32-bit value as upper-case hex"] = v32.ToString("X8", CultureInfo.InvariantCulture),
                ["a 32-bit value as its little-endian bytes in hex"] = Convert.ToHexString(BitConverter.GetBytes(v32)).ToLowerInvariant(),
                ["a 64-bit value in decimal"] = v64.ToString(CultureInfo.InvariantCulture),
                ["a 64-bit value as hex"] = v64.ToString("x16", CultureInfo.InvariantCulture),
                ["a float in its shortest form"] = ((float)single.Value).ToString("R", CultureInfo.InvariantCulture),
                ["a double"] = ((double)dbl.Value).ToString("R", CultureInfo.InvariantCulture),
                ["the first eight digits of an id"] = _canary.OtherAvatar.ToString().Replace("-", "").Substring(0, 8),
            };
            foreach (var leak in leaks)
            {
                string tampered = _text + "\n{\"k\":\"pkt\",\"x\":\"" + leak.Value + "\"}\n";
                Assert.That(Findings(tampered, _canary), Is.Not.Empty, leak.Key + " must be found");
            }

            string raw = new string(BitConverter.GetBytes(v64).Select(b => (char)b).ToArray());
            Assert.That(Findings(_text + raw, _canary), Is.Not.Empty, "a 64-bit value as raw little-endian bytes");
            raw = new string(BitConverter.GetBytes(v32).Reverse().Select(b => (char)b).ToArray());
            Assert.That(Findings(_text + raw, _canary), Is.Not.Empty, "a 32-bit value as raw big-endian bytes");
        }

        /// <summary>The numeric fields the first review reproduced as leaks (grid coordinates, time of day, prices, land and prim counts, estates, checksums, the 64-bit transfer id, group data, window size, session totals).</summary>
        private static readonly string[] ReviewedLeaks =
        {
            "MinX", "MaxX", "MinY", "MaxY", "SunPhase", "SecPerDay", "SecPerYear", "SunHour", "SalePrice", "OwnershipCost", "ClaimPrice", "RentPrice", "PassPrice", "Price", "PriceForListing", "DefaultPayPrice", "PayButton",
            "PricePerMeter", "LandTaxCurrent", "ObjectTaxCurrent", "LightTaxCurrent", "GroupTaxCurrent", "LandTaxEstimate", "ObjectTaxEstimate", "LightTaxEstimate", "GroupTaxEstimate", "ParcelDirFeeCurrent", "ParcelDirFeeEstimate",
            "Extra", "Extra2", "Area", "MaxPrims", "OwnerPrims", "GroupPrims", "OtherPrims", "SelectedPrims", "TotalPrims", "SimWideMaxPrims", "SimWideTotalPrims", "ParcelPrimBonus", "ParcelFlags", "Category", "LocalID", "AuctionID",
            "ActualArea", "BillableArea", "Dwell", "WaterHeight", "TerrainStartHeight00", "TerrainStartHeight01", "TerrainStartHeight10", "TerrainStartHeight11", "TerrainHeightRange00", "TerrainHeightRange01", "TerrainHeightRange10",
            "TerrainHeightRange11", "RegionFlags", "IsEstateManager", "CPUClassID", "CPURatio", "RegionFlagsExtended", "RegionProtocols", "ParentEstateID", "EstateID", "ParentEstate", "KickedFromEstateID", "CRC", "MuteCRC", "ID",
            "GroupPowers", "AgentPowers", "Powers", "PowersMask", "GroupMembershipCount", "MembershipFee", "GroupRolesCount", "MemberCount", "Height", "Width", "RunTime", "MetersTraveled", "RegionsVisited", "SysRAM",
            "Time", "UsecSinceStart", "X", "Contribution", "CreationDate", "PID",
        };

        [TestCaseSource(nameof(ReviewedLeaks))]
        public void A_field_the_review_reproduced_as_a_leak_is_never_written_as_a_value(string name)
        {
            // Every message the canary built that has such a field: its seeded value is not in the signature in any form, and its shape holds no min or max, unless the allowlist names that very pair.
            List<Seed> seeds = _canary.Seeds.Where(s => s.Field == name && !IsWritten(s)).ToList();
            Assert.That(seeds, Is.Not.Empty, "the canary built no message with a field called " + name);
            HashSet<string> keys = new HashSet<string>(ValuesWrittenFor(_text));
            byte[] latin = Encoding.Latin1.GetBytes(_text);
            foreach (Seed seed in seeds)
            {
                Assert.That(keys, Does.Not.Contain(seed.Key), seed.Key + " has a min or max");
                if (seed.IsWide)
                    Assert.That(SeedFindings(_text, latin, seed), Is.Empty, seed.Key);
            }
        }

        private string ReduceWith(NumberPolicy policy)
        {
            return SignatureWriter.ToText(Reducer.Reduce(new MemoryStream(_canary.Bytes), new ReduceOptions { Scenario = "canary", Grid = "halcyon", Run = 1, HalcyonCommit = "abc1234", Policy = policy }));
        }

        [TestCase("Time")]
        [TestCase("UsecSinceStart")]
        [TestCase("X")]
        [TestCase("Contribution")]
        [TestCase("CreationDate")]
        [TestCase("PID")]
        public void A_mutant_that_drops_a_denylist_entry_and_allowlists_its_field_is_caught(string name)
        {
            // The first review removed each of these names from the code and the guide and every test stayed green. With numbers default-deny the removal alone changes nothing (below), so the mutant that can leak
            // is the one that also allowlists the field: both the seeded value and the shape then show it.
            Seed seed = _canary.Seeds.First(s => s.Field == name && s.IsWide);
            NumberPolicy mutant = new NumberPolicy(FieldPolicy.Allowlist.Append(new AllowedNumber(seed.Message, seed.Block, seed.Field, "a mutant")), n => n != name && FieldPolicy.IsDenied(n));
            string text = ReduceWith(mutant);
            Assert.That(Findings(text, _canary), Has.Some.Contain("seed " + seed.Key), "the seeded value of " + seed.Key + " is found in the mutant's signature");
            Assert.That(ValuesWrittenFor(text), Does.Contain(seed.Key), "and its shape has a min and a max");
        }

        [TestCase("Time")]
        [TestCase("UsecSinceStart")]
        [TestCase("X")]
        [TestCase("Contribution")]
        [TestCase("CreationDate")]
        [TestCase("PID")]
        public void Dropping_a_denylist_entry_alone_changes_nothing_because_a_number_is_closed_by_default(string name)
        {
            // Red is impossible here by design, and this says so: the denylist is a second lock on a door that is already shut.
            NumberPolicy mutant = new NumberPolicy(FieldPolicy.Allowlist, n => n != name && FieldPolicy.IsDenied(n));
            string text = ReduceWith(mutant);
            Assert.That(Findings(text, _canary), Is.Empty);
            Assert.That(ValuesWrittenFor(text).Where(k => k.EndsWith("." + name, StringComparison.Ordinal)), Is.Empty);
        }

        [Test]
        public void A_mutant_that_allowlists_a_whole_message_is_caught_by_the_canary()
        {
            NumberPolicy mutant = new NumberPolicy(FieldPolicy.Allowlist.Concat(new[]
            {
                new AllowedNumber("MapBlockRequest", "AgentData", "Flags", "a mutant"),
                new AllowedNumber("MoneyTransferRequest", "MoneyData", "TransactionType", "a mutant"),
                new AllowedNumber("ParcelProperties", "ParcelData", "TotalPrims", "a mutant"),
            }), FieldPolicy.IsDenied);
            string text = ReduceWith(mutant);
            Assert.That(Findings(text, _canary), Has.Some.Contain("seed ParcelProperties.ParcelData.TotalPrims"));
            Assert.That(Findings(text, _canary), Has.Some.Contain("seed MoneyTransferRequest.MoneyData.TransactionType"));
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
