using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace Halcyon.DevGrid.Tests
{
    /// <summary>
    /// The inventory overlay's HAProxy (deploy/compose/config/inventory/haproxy.cfg) logs to the container's stdout. A control path
    /// carries the service token and an ADDCAP carries a viewer's secure session id, and a capability URL is bearer-like, so
    /// neither front may log a request path (brief 34 review, item 1).
    /// </summary>
    [TestFixture]
    public class InventoryBalancerConfigTests
    {
        // Every log-format variable that can carry the request line, its path or its query, or a header.
        private static readonly string[] PathVariables = { "r", "HU", "HP", "HQ", "HPO", "hr", "hs", "ht", "hrl", "hsl" };

        private static Dictionary<string, List<string>> Sections()
        {
            string root = null;
            for (DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                {
                    root = directory.FullName;
                    break;
                }
            }

            Assert.That(root, Is.Not.Null);
            Dictionary<string, List<string>> sections = new Dictionary<string, List<string>>();
            List<string> current = null;
            foreach (string raw in File.ReadAllLines(Path.Combine(root, "deploy", "compose", "config", "inventory", "haproxy.cfg")))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#"))
                    continue;
                if (!raw.StartsWith(" ") && !raw.StartsWith("\t"))
                {
                    current = new List<string>();
                    sections[line] = current;
                }
                else
                {
                    current?.Add(line);
                }
            }
            return sections;
        }

        [Test]
        public void TheControlFrontDoesNotLogAtAll()
        {
            List<string> control = Sections()["frontend control"];
            Assert.That(control, Has.Member("no log"), "frontend control must say `no log`: its request paths carry the token and secure session ids");
            Assert.That(control.Any(l => l.StartsWith("log ") && !l.StartsWith("log global")), Is.False);
        }

        [Test]
        public void TheViewerFrontLogsWithAFormatThatHasNoRequestPathOrHeader()
        {
            List<string> viewers = Sections()["frontend viewers"];
            string format = viewers.FirstOrDefault(l => l.StartsWith("log-format "));
            Assert.That(format, Is.Not.Null, "frontend viewers needs its own log-format: option httplog logs the capability URL");
            Assert.That(format, Does.Not.Contain("%["), "no sample fetches in the viewers' log-format");
            string[] used = System.Text.RegularExpressions.Regex.Matches(format, "%([A-Za-z]+)").Select(m => m.Groups[1].Value).ToArray();
            foreach (string variable in PathVariables)
                Assert.That(used, Has.No.Member(variable), "the viewers' log-format must not use %" + variable);
        }

        [Test]
        public void NoSectionCanLogARequestPathThroughTheDefaults()
        {
            Dictionary<string, List<string>> sections = Sections();
            foreach (KeyValuePair<string, List<string>> front in sections.Where(s => s.Key.StartsWith("frontend ")))
            {
                bool silent = front.Value.Contains("no log");
                string own = front.Value.FirstOrDefault(l => l.StartsWith("log-format "));
                // `option httplog` in the defaults is what logs the path; a front is safe if it is silent or replaces the format.
                Assert.That(silent || own != null, Is.True, front.Key + " inherits option httplog and would log request paths");
            }
        }
    }
}
