/*
 * Copyright (c) InWorldz Halcyon Developers
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The login response against the rules of the XML-RPC reader that Linden Lab's viewer has used since July 2024
    /// (Firestorm 7; handoff brief 27 item 1). That reader is stricter than the one before it: numbers are read with
    /// std::stoi / std::stod, so an empty or non-numeric int or boolean fails the whole response; a value has at most
    /// one child element; a member holds only a name and a value, and the name is not empty; an array holds exactly
    /// one data element. The checks below are written from those rules and walk the XML of the real response.
    /// </summary>
    [TestFixture]
    public class LoginResponseParserRulesTests
    {
        /// <summary>Members the viewer reads as numbers: whatever their wire type, the text must parse as one.</summary>
        private static readonly string[] NumericMembers =
        {
            "circuit_code", "sim_port", "http_port", "region_x", "region_y", "seconds_since_epoch", "max-agent-groups", "cof_version",
        };

        [Test]
        public async Task TheLoginResponseSatisfiesTheStrictXmlRpcReader()
        {
            ViewerAccount account = await ViewerWorld.Current.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(ViewerWorld.Current, account))
            {
                List<string> failures = Check(viewer.RawLoginResponse);
                Assert.That(failures, Is.Empty, string.Join("\n", failures) + "\n" + viewer.RawLoginResponse);
            }
        }

        [Test]
        public async Task EveryMemberTheViewerReadsAsANumberParsesAsOne()
        {
            ViewerAccount account = await ViewerWorld.Current.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(ViewerWorld.Current, account))
            {
                XElement root = Struct(viewer.RawLoginResponse);
                foreach (string name in NumericMembers)
                {
                    XElement member = root.Elements("member").FirstOrDefault(m => (string)m.Element("name") == name);
                    Assert.That(member, Is.Not.Null, name + " is missing from the login response.");
                    XElement value = member.Element("value");
                    string text = Scalar(value);
                    Assert.That(int.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _), Is.True,
                        name + " is not a number: '" + text + "'");
                }

                // The inventory skeleton: each folder's type_default and version are numbers, and its ids are present.
                XElement skeleton = root.Elements("member").First(m => (string)m.Element("name") == "inventory-skeleton").Element("value");
                int folders = 0;
                foreach (XElement folder in skeleton.Element("array").Element("data").Elements("value").Select(v => v.Element("struct")))
                {
                    folders++;
                    foreach (string name in new[] { "type_default", "version" })
                    {
                        XElement member = folder.Elements("member").FirstOrDefault(m => (string)m.Element("name") == name);
                        Assert.That(member, Is.Not.Null, "A skeleton folder has no " + name);
                        string text = Scalar(member.Element("value"));
                        Assert.That(int.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _), Is.True, name + ": '" + text + "'");
                    }
                }
                Assert.That(folders, Is.GreaterThan(0));
            }
        }

        [Test]
        public void TheRulesRefuseWhatTheViewersReaderRefuses()
        {
            Assert.That(Check(Response("<value><boolean>true</boolean></value>")), Is.Not.Empty, "boolean text");
            Assert.That(Check(Response("<value><int/></value>")), Is.Not.Empty, "empty int");
            Assert.That(Check(Response("<value><i4>99999999999</i4></value>")), Is.Not.Empty, "an int that does not fit");
            Assert.That(Check(Response("<value><double></double></value>")), Is.Not.Empty, "empty double");
            Assert.That(Check(Response("<value><string>a</string><string>b</string></value>")), Is.Not.Empty, "two children in a value");
            Assert.That(Check(Response("<value><struct><member><name></name><value><string>a</string></value></member></struct></value>")), Is.Not.Empty, "empty member name");
            Assert.That(Check(Response("<value><struct><member><name>a</name><value><string>a</string></value><extra/></member></struct></value>")), Is.Not.Empty, "extra member child");
            Assert.That(Check(Response("<value><array><data/><data/></array></value>")), Is.Not.Empty, "two data");
            Assert.That(Check(Response("<value><array></array></value>")), Is.Not.Empty, "no data");
            Assert.That(Check(Response("<value><struct><member><name>a</name><value><i4>1</i4></value></member></struct></value>")), Is.Empty, "a good one");
        }

        private static string Response(string value)
        {
            return "<?xml version=\"1.0\"?><methodResponse><params><param>" + value + "</param></params></methodResponse>";
        }

        // ---- the rules ----

        private static XElement Struct(string xml)
        {
            return XDocument.Parse(xml).Root.Element("params").Element("param").Element("value").Element("struct");
        }

        private static string Scalar(XElement value)
        {
            XElement typed = value.Elements().SingleOrDefault();
            return typed != null ? typed.Value : value.Value;
        }

        internal static List<string> Check(string xml)
        {
            List<string> failures = new List<string>();
            XDocument document = XDocument.Parse(xml);
            XElement root = document.Root;
            if (root.Name.LocalName != "methodResponse")
                failures.Add("the root is not methodResponse: " + root.Name);

            // params/param/value, exactly one.
            XElement parameters = root.Element("params");
            if (parameters == null || parameters.Elements("param").Count() != 1 || parameters.Element("param").Elements("value").Count() != 1)
                failures.Add("a response is exactly one params/param/value");

            foreach (XElement value in root.Descendants("value"))
                CheckValue(value, Path(value), failures);
            foreach (XElement member in root.Descendants("member"))
                CheckMember(member, Path(member), failures);
            foreach (XElement array in root.Descendants("array"))
                CheckArray(array, Path(array), failures);
            return failures;
        }

        private static void CheckValue(XElement value, string path, List<string> failures)
        {
            // A value may have only one child element.
            if (value.Elements().Count() > 1)
                failures.Add(path + ": a value has more than one child element");

            XElement typed = value.Elements().FirstOrDefault();
            if (typed == null)
                return;   // bare text (or nothing) is a string.

            string text = typed.Value.Trim();
            switch (typed.Name.LocalName)
            {
                case "int":
                case "i4":
                    // std::stoi: a number that fits an int, nothing before it.
                    if (!int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
                        failures.Add(path + ": <" + typed.Name.LocalName + "> '" + typed.Value + "' is not an integer");
                    break;
                case "boolean":
                    // Read with std::stoi as well: 'true' throws.
                    if (!int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
                        failures.Add(path + ": <boolean> '" + typed.Value + "' is not 0 or 1");
                    break;
                case "double":
                    // std::stod: a number, invariant culture, and it fits.
                    if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) || double.IsInfinity(d))
                        failures.Add(path + ": <double> '" + typed.Value + "' is not a number");
                    break;
                case "struct":
                case "array":
                case "string":
                case "base64":
                case "dateTime.iso8601":
                case "nil":
                    break;
                default:
                    failures.Add(path + ": unknown value type <" + typed.Name.LocalName + ">");
                    break;
            }
        }

        private static void CheckMember(XElement member, string path, List<string> failures)
        {
            // A member holds only a name and a value, and the name is not empty.
            foreach (XElement child in member.Elements())
                if (child.Name.LocalName != "name" && child.Name.LocalName != "value")
                    failures.Add(path + ": a member has a <" + child.Name.LocalName + "> child");
            if (member.Elements("name").Count() != 1 || member.Elements("value").Count() != 1)
                failures.Add(path + ": a member has exactly one name and one value");
            else if (string.IsNullOrEmpty((string)member.Element("name")))
                failures.Add(path + ": a member has an empty name");
        }

        private static void CheckArray(XElement array, string path, List<string> failures)
        {
            // An array holds exactly one data element, and data holds only values.
            if (array.Elements().Count() != 1 || array.Elements("data").Count() != 1)
                failures.Add(path + ": an array holds exactly one <data>");
            else if (array.Element("data").Elements().Any(e => e.Name.LocalName != "value"))
                failures.Add(path + ": array data holds something other than values");
        }

        private static string Path(XElement element)
        {
            Stack<string> names = new Stack<string>();
            for (XElement e = element; e != null; e = e.Parent)
            {
                string name = e.Name.LocalName;
                if (e.Name.LocalName == "member")
                    name = "member[" + (string)e.Element("name") + "]";
                names.Push(name);
            }
            return string.Join("/", names);
        }
    }
}
