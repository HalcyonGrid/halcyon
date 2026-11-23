using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Halcyon.WireCompare.Leap;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>The guide's driver chapters (docs/wire-comparison.md, brief 51 stage C) held to the code: the framing example parses, the error codes and reasons it lists are the code's, the commands it names exist, and it says what is not verified.</summary>
    [TestFixture]
    public class DriverGuideTests
    {
        private static string Guide([CallerFilePath] string thisFile = "")
        {
            return File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile), "..", "..", "docs", "wire-comparison.md")));
        }

        [Test]
        public void The_framing_example_in_the_guide_is_bytes_the_codec_reads()
        {
            string guide = Guide();
            Match hex = Regex.Match(guide, @"^(3c3f204c4c53442f42696e617279203f3e0a [0-9a-f ]+)$", RegexOptions.Multiline);
            Assert.That(hex.Success, Is.True, "the guide has the hex of the first message");
            byte[] bytes = LeapBytes.FromHex(hex.Groups[1].Value);
            Assert.That(bytes, Has.Length.EqualTo(112), "the guide says 112 bytes");
            Assert.That(guide, Does.Contain("`112:`"));
            LlsdMap message = (LlsdMap)Llsd.ParseBinary(bytes);
            Assert.That(message["pump"], Is.EqualTo("4f7c0d1e-reply"));
            Assert.That(((LlsdMap)message["data"])["command"], Is.EqualTo("9a8b-leap"));
            string request = Guide();
            Assert.That(request, Does.Contain("{'pump':'FSTest','data':{'op':'version','reply':'4f7c0d1e-reply','reqid':i1}}"));
            string written = System.Text.Encoding.UTF8.GetString(Llsd.ToNotation(new LlsdMap { ["pump"] = "FSTest", ["data"] = new LlsdMap { ["op"] = "version", ["reply"] = "4f7c0d1e-reply", ["reqid"] = 1 } }));
            Assert.That(written, Is.EqualTo("{'pump':'FSTest','data':{'op':'version','reply':'4f7c0d1e-reply','reqid':i1}}"));
        }

        [Test]
        public void The_guide_lists_the_error_codes_and_the_reasons_the_code_has()
        {
            string guide = Guide();
            foreach (string code in ViewerApi.ErrorCodes)
                Assert.That(guide, Does.Contain("`" + code + "`").Or.Contain("(`" + code + "`)").Or.Contain(code), code);
            foreach (string error in new[] { "replaced", "stopped", "teleport in progress", "logging out", "disconnected", "not in world", "no avatar or region", "the viewer is exiting", "the LEAP child exited" })
                Assert.That(guide, Does.Contain(error), error);
            foreach (string reason in DriverLogSchema.Reasons.Where(r => r != "complete"))
                Assert.That(guide, Does.Contain("`" + reason + "`"), reason);
            Assert.That(guide, Does.Contain("`interrupted`"));
        }

        [Test]
        public void The_guide_names_every_verb_option_and_command_the_driver_has()
        {
            string guide = Guide();
            foreach (string said in new[]
            {
                "halcyon-wire viewer", "halcyon-wire trigger", "--start-viewer", "--unattended", "--keep-driver-log", "--sig-dir", "--driver-log", "--viewer-grid", "HALCYON_WIRE_VIEWER", "~/.config/halcyon-wire/grids",
                "/wire stop", "/wire next", "/wire list", "/wire status", "driver.status.json", ".driver.jsonl", "$XDG_RUNTIME_DIR/halcyon-wire/control", "DriverSourceGuardTests", "What is verified, and what is not",
                "Viewer updates", "region_seq", "LLCommandDispatcher", "`[7041, \"mark%20<name>\"]`", "FSTest", "contract version 1",
            })
                Assert.That(guide, Does.Contain(said), said);
            Assert.That(guide, Does.Not.Contain("is not built yet"));
            Assert.That(guide, Does.Not.Contain("arrives in stage C"));
        }

        [Test]
        public void The_guide_says_what_is_not_verified_and_what_is_not_built_and_which_rezzer_decision_was_made()
        {
            string guide = Guide();
            foreach (string said in new[]
            {
                "nobody has built or run the patched viewer", "Neither has met the viewer's own parser", "Not verified", "Not built", "Stage C did not build the rezzer either", "no stock `hold`", "a teleport is a `hand` step on purpose",
            })
                Assert.That(guide, Does.Contain(said).IgnoreCase, said);
        }

        [Test]
        public void The_guide_and_the_usage_agree_on_the_driver_verbs()
        {
            StringWriter o = new StringWriter();
            Program.Run(new[] { "--help" }, o, new StringWriter());
            string usage = o.ToString();
            foreach (string verb in new[] { "viewer", "trigger", "run", "drive" })
                Assert.That(usage, Does.Contain("halcyon-wire " + verb), verb);
            Assert.That(usage, Does.Contain("--driver-log"));
            Assert.That(usage, Does.Contain("refuses Second Life"));
            Assert.That(usage, Does.Not.Contain("not built yet"));
        }

        [Test]
        public void The_tool_and_the_guide_cite_no_viewer_tree_no_handoff_folder_no_sibling_repository_and_not_the_toolkit()
        {
            string root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile()), "..", ".."));
            List<string> files = Directory.GetFiles(Path.Combine(root, "tools", "Halcyon.WireCompare"), "*.*", SearchOption.AllDirectories).Where(f => !f.Contains("/obj/") && !f.Contains("/bin/")).ToList();
            files.Add(Path.Combine(root, "docs", "wire-comparison.md"));
            foreach (string file in files)
            {
                string text = File.ReadAllText(file);
                foreach (string forbidden in new[] { "phoenix-firestorm", "/viewers/", "halcyon-modernization", "handoff/", "Anaximander" })
                    Assert.That(text, Does.Not.Contain(forbidden), Path.GetFileName(file) + ": " + forbidden);
                Assert.That(Regex.IsMatch(text, "my-?world", RegexOptions.IgnoreCase), Is.False, Path.GetFileName(file));
            }
        }

        private static string ThisFile([CallerFilePath] string thisFile = "")
        {
            return thisFile;
        }
    }
}
