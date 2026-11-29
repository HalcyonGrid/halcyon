using System.Collections.Generic;
using System.Linq;
using System.Text;
using Halcyon.Phlox.Compiler;
using Halcyon.Phlox.Types;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using Halcyon.Scripting.LslSyntax;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The script editor's syntax file, <c>LSLSyntax</c> and <c>ScriptDefinitions</c> (handoff brief 20 session C item 7, <c>docs/script-editor-syntax.md</c>; Firestorm
    /// <c>llsyntaxid.cpp</c>, <c>llkeywords.cpp</c>): <b>generated from Phlox's own tables</b>, so the editor knows what Halcyon compiles. These tests read the generated file back as a viewer does and hold
    /// every function, alias, constant and event of the tables to it: <b>a function added to the tables without reaching the file fails here</b>.
    /// </summary>
    [TestFixture]
    public class LslSyntaxDocumentTests
    {
        private static OSDMap Parse(byte[] bytes)
        {
            return (OSDMap)OSDParser.DeserializeLLSDXml(Encoding.UTF8.GetString(bytes));
        }

        private static OSDMap Keywords() { return Parse(LslSyntaxDocument.Current.KeywordsBytes); }

        private static string[] ArgumentNames(OSDMap entry)
        {
            return ((OSDArray)entry["arguments"]).Cast<OSDMap>().Select(a => a.Keys.Single()).ToArray();
        }

        private static string[] ArgumentTypes(OSDMap entry)
        {
            return ((OSDArray)entry["arguments"]).Cast<OSDMap>().Select(a => ((OSDMap)a.Values.Single())["type"].AsString()).ToArray();
        }

        private static string TypeName(VarType type) { return type.ToString().ToLowerInvariant(); }

        // ---- the format the viewer reads

        [Test]
        public void TheFileHasTheSchemaVersionAndTheGroupsTheViewerReads()
        {
            OSDMap file = Keywords();

            Assert.That(file["llsd-lsl-syntax-version"].AsInteger(), Is.EqualTo(2), "LLSD_SYNTAX_LSL_VERSION_EXPECTED in llsyntaxid.cpp");
            Assert.That(file.Keys, Is.SupersetOf(new[] { "functions", "constants", "events", "controls", "types" }));
            Assert.That(file.Keys.Except(new[] { "llsd-lsl-syntax-version", "functions", "constants", "events", "controls", "types" }), Is.Empty);
        }

        [Test]
        public void ControlsAndTypesAreTheLanguageKeywords()
        {
            OSDMap file = Keywords();

            Assert.That(((OSDMap)file["controls"]).Keys, Is.EquivalentTo(new[] { "default", "do", "else", "for", "if", "jump", "return", "state", "while" }));
            Assert.That(((OSDMap)file["types"]).Keys, Is.EquivalentTo(new[] { "float", "integer", "key", "list", "rotation", "string", "vector" }));
            foreach (string group in new[] { "controls", "types" })
                foreach (KeyValuePair<string, OSD> entry in (OSDMap)file[group])
                    Assert.That(((OSDMap)entry.Value)["tooltip"].AsString(), Is.Not.Empty, entry.Key + ": our own words, a line each");
        }

        // ---- every function, constant and event of the tables

        [Test]
        public void EveryPhloxFunctionIsInTheFileWithItsSignature()
        {
            OSDMap functions = (OSDMap)Keywords()["functions"];
            List<string> problems = new List<string>();

            foreach (FunctionSig sig in Defaults.SystemMethods.Values)
            {
                if (!functions.TryGetValue(sig.FunctionName, out OSD found))
                {
                    problems.Add("missing: " + sig.FunctionName);
                    continue;
                }
                OSDMap entry = (OSDMap)found;
                if (entry["return"].AsString() != TypeName(sig.ReturnType))
                    problems.Add(sig.FunctionName + ": return " + entry["return"].AsString());
                if (!ArgumentNames(entry).SequenceEqual(sig.ParamNames ?? new string[0]))
                    problems.Add(sig.FunctionName + ": argument names " + string.Join(",", ArgumentNames(entry)));
                if (!ArgumentTypes(entry).SequenceEqual((sig.ParamTypes ?? new VarType[0]).Select(TypeName)))
                    problems.Add(sig.FunctionName + ": argument types " + string.Join(",", ArgumentTypes(entry)));
            }

            Assert.That(problems, Is.Empty);
        }

        /// <summary>The functions the LSL gap check added (docs/lsl-coverage.md), by name, so that the editor's file is held to every one of them and not only to the table as a whole.</summary>
        private static readonly string[] GapCheckFunctions =
        {
            "llOrd", "llChar", "llReplaceSubString", "llHash", "llXorBase64",
            "llList2ListSlice", "llListFindStrided", "llListFindListNext", "llListSortStrided",
            "llComputeHash", "llHMAC", "llSHA256String", "llsRGB2Linear", "llLinear2sRGB",
            "llGetInventoryDesc", "llGetObjectLinkKey", "llName2Key",
            "llGetDayLength", "llGetDayOffset", "llGetRegionDayLength", "llGetRegionDayOffset", "llGetRegionTimeOfDay",
            "llGetSunRotation", "llGetRegionSunRotation", "llGetMoonRotation", "llGetRegionMoonRotation",
        };

        [Test]
        public void EveryFunctionOfTheGapCheckIsInTheFileWithItsSignatureAndNoGodMark()
        {
            OSDMap functions = (OSDMap)Keywords()["functions"];
            foreach (string name in GapCheckFunctions)
            {
                Assert.That(Defaults.SystemMethods.ContainsKey(name), Is.True, name + " is in the Phlox table");
                Assert.That(functions.TryGetValue(name, out OSD found), Is.True, name + " is in the editor's file");
                OSDMap entry = (OSDMap)found;
                Assert.That(entry["return"].AsString(), Is.EqualTo(TypeName(Defaults.SystemMethods[name].ReturnType)).Or.EqualTo("void"), name);
                Assert.That(ArgumentNames(entry), Is.EqualTo(Defaults.SystemMethods[name].ParamNames), name);
                Assert.That(entry.ContainsKey("god-mode") && entry["god-mode"].AsBoolean(), Is.False, name + " is no god function");
            }
        }

        [Test]
        public void EveryHalcyonOnlyFunctionAndItsHalAliasIsInTheFile()
        {
            OSDMap functions = (OSDMap)Keywords()["functions"];
            string[] halcyonOnly = Defaults.SystemMethods.Keys.Where(n => n.StartsWith("iw") || n.StartsWith("bot") || (n.Length > 3 && n.StartsWith("hal") && char.IsUpper(n[3]))).ToArray();   // and the hal-only ones (ADR phlox/0010 amendment)

            Assert.That(halcyonOnly.Length, Is.GreaterThan(50), "the iw and bot families are there to find");
            foreach (string name in halcyonOnly)
                Assert.That(functions.ContainsKey(name), Is.True, name);

            // ADR phlox/0010: iwName may be written halName; the compiler accepts both, so the editor knows both.
            foreach (string name in Defaults.SystemMethods.Keys.Where(n => HalAliases.ForFunction(n) != null))
            {
                string alias = HalAliases.ForFunction(name);
                Assert.That(functions.ContainsKey(alias), Is.True, alias);
                Assert.That(((OSDMap)functions[alias])["return"].AsString(), Is.EqualTo(((OSDMap)functions[name])["return"].AsString()));
                Assert.That(ArgumentNames((OSDMap)functions[alias]), Is.EqualTo(ArgumentNames((OSDMap)functions[name])));
            }
        }

        [Test]
        public void TheFileHoldsNothingTheTablesDoNot()
        {
            OSDMap functions = (OSDMap)Keywords()["functions"];
            HashSet<string> known = new HashSet<string>(Defaults.SystemMethods.Keys);
            foreach (string name in Defaults.SystemMethods.Keys.Select(HalAliases.ForFunction).Where(a => a != null))
                known.Add(name);

            Assert.That(functions.Keys.Where(k => !known.Contains(k)), Is.Empty, "a name the compiler would reject is not offered");
        }

        /// <summary>The file is XML: a control character in a value (NAK is U+0015) is written <c>\xNN</c>.</summary>
        private static string Shown(string value)
        {
            return string.Concat(value.Select(c => c < ' ' && c != '\t' && c != '\n' && c != '\r' ? "\\x" + ((int)c).ToString("X2") : c.ToString()));
        }

        [Test]
        public void EveryPhloxConstantAndItsHalAliasIsInTheFileWithTypeAndValue()
        {
            OSDMap constants = (OSDMap)Keywords()["constants"];
            List<string> problems = new List<string>();

            foreach (ConstantSymbol constant in DefaultConstants.Constants.Values)
            {
                foreach (string name in new[] { constant.Name, HalAliases.ForConstant(constant.Name) }.Where(n => n != null))
                {
                    if (!constants.TryGetValue(name, out OSD found))
                    {
                        problems.Add("missing: " + name);
                        continue;
                    }
                    OSDMap entry = (OSDMap)found;
                    if (entry["type"].AsString() != constant.Type.Name)
                        problems.Add(name + ": type " + entry["type"].AsString());
                    if (entry["value"].AsString() != Shown(constant.ConstValue))
                        problems.Add(name + ": value " + entry["value"].AsString());
                }
            }

            Assert.That(problems, Is.Empty);
            Assert.That(constants.Count, Is.GreaterThanOrEqualTo(DefaultConstants.Constants.Count));
        }

        [Test]
        public void EveryEventIsInTheFileWithNamedArguments()
        {
            OSDMap events = (OSDMap)Keywords()["events"];
            SupportedEventList list = new SupportedEventList();

            foreach (FunctionSig sig in list.All)
            {
                Assert.That(events.TryGetValue(sig.FunctionName, out OSD found), Is.True, sig.FunctionName);
                OSDMap entry = (OSDMap)found;
                Assert.That(ArgumentTypes(entry), Is.EqualTo(sig.ParamTypes.Select(TypeName)), sig.FunctionName);
                Assert.That(ArgumentNames(entry).Distinct().Count(), Is.EqualTo(sig.ParamTypes.Length), sig.FunctionName + ": a name for every argument");
            }
            Assert.That(events.Count, Is.EqualTo(list.All.Count()));
            Assert.That(LslSyntaxDocument.EventArgumentNames.Keys, Is.SupersetOf(list.All.Select(e => e.FunctionName)), "a new event in the table needs its argument names here (an unnamed one is still offered, with generic names)");
            foreach (FunctionSig sig in list.All)
                Assert.That(LslSyntaxDocument.EventArgumentNames[sig.FunctionName].Length, Is.EqualTo(sig.ParamTypes.Length), sig.FunctionName);
        }

        [Test]
        public void TheGodFunctionsAreMarkedAsTheEngineGatesThem()
        {
            OSDMap functions = (OSDMap)Keywords()["functions"];

            // The one gate in LSLSystemAPI (GodFunctionsAllowed): llSetObjectPermMask, llSetInventoryPermMask, llGodLikeRezObject.
            string[] marked = functions.Where(f => ((OSDMap)f.Value).ContainsKey("god-mode")).Select(f => f.Key).ToArray();
            Assert.That(marked, Is.EquivalentTo(new[] { "llGodLikeRezObject", "llSetInventoryPermMask", "llSetObjectPermMask" }));
            foreach (string name in marked)
                Assert.That(((OSDMap)functions[name])["god-mode"].AsBoolean(), Is.True, name);
        }

        [Test]
        public void NothingIsClaimedThatHalcyonDoesNotKnow()
        {
            OSDMap functions = (OSDMap)Keywords()["functions"];

            foreach (KeyValuePair<string, OSD> entry in functions)
            {
                OSDMap function = (OSDMap)entry.Value;
                Assert.That(function.ContainsKey("sleep"), Is.False, entry.Key + ": no sleep time is made up");
                Assert.That(function["energy"].AsReal(), Is.LessThan(0), entry.Key + ": Halcyon has no energy; a negative one hides the line in the editor's tooltip");
                Assert.That(function.ContainsKey("deprecated"), Is.False, entry.Key);
            }
        }

        [Test]
        public void AnAliasSaysWhatItIsAndTheOriginalsAreNotScrapedFromAnyDocs()
        {
            OSDMap functions = (OSDMap)Keywords()["functions"];

            Assert.That(((OSDMap)functions["halGiveMoney"])["tooltip"].AsString(), Does.Contain("iwGiveMoney"));
            Assert.That(((OSDMap)functions["llSin"]).ContainsKey("tooltip"), Is.False, "name and signature only: Halcyon has no tooltip of its own for it");
        }

        // ---- deterministic, bounded, and keyed by its content

        [Test]
        public void TheSameTablesGiveTheSameBytesAndTheIdIsTheContentsHash()
        {
            LslSyntaxDocument a = LslSyntaxDocument.BuildFromTables(), b = LslSyntaxDocument.BuildFromTables();

            Assert.That(a.KeywordsBytes, Is.EqualTo(b.KeywordsBytes));
            Assert.That(a.DefinitionsBytes, Is.EqualTo(b.DefinitionsBytes));
            Assert.That(a.SyntaxId, Is.EqualTo(b.SyntaxId));
            Assert.That(a.SyntaxId, Is.Not.EqualTo(UUID.Zero));
            Assert.That(LslSyntaxDocument.Current, Is.SameAs(LslSyntaxDocument.Current), "built once and kept");
            Assert.That(LslSyntaxDocument.Current.KeywordsBytes, Is.EqualTo(a.KeywordsBytes));
        }

        [Test]
        public void AFunctionAddedToTheTablesReachesTheFileAndChangesTheId()
        {
            Dictionary<string, FunctionSig> tables = new Dictionary<string, FunctionSig>(Defaults.SystemMethods)
            {
                ["iwBrandNew"] = new FunctionSig { FunctionName = "iwBrandNew", ReturnType = VarType.Integer, ParamTypes = new[] { VarType.String }, ParamNames = new[] { "what" }, TableIndex = 9999 },
            };

            LslSyntaxDocument bigger = LslSyntaxDocument.Build(tables, DefaultConstants.Constants.Values, new SupportedEventList().All);
            OSDMap functions = (OSDMap)Parse(bigger.KeywordsBytes)["functions"];

            Assert.That(functions.ContainsKey("iwBrandNew"), Is.True, "the file is made from the tables, so a new function is in it");
            Assert.That(functions.ContainsKey("halBrandNew"), Is.True);
            Assert.That(ArgumentNames((OSDMap)functions["iwBrandNew"]), Is.EqualTo(new[] { "what" }));
            Assert.That(bigger.SyntaxId, Is.Not.EqualTo(LslSyntaxDocument.Current.SyntaxId), "the viewer keeps a copy per id: a changed file has a new one");
        }

        [Test]
        public void ANewConstantAndANewEventReachTheFileToo()
        {
            List<ConstantSymbol> constants = DefaultConstants.Constants.Values.ToList();
            constants.Add(new ConstantSymbol("IW_BRAND_NEW", SymbolTable.INT, "7"));
            List<FunctionSig> events = new SupportedEventList().All.ToList();
            events.Add(new FunctionSig { FunctionName = "brand_new", ReturnType = VarType.Void, ParamTypes = new[] { VarType.Integer }, TableIndex = 99 });

            LslSyntaxDocument document = LslSyntaxDocument.Build(Defaults.SystemMethods, constants, events);
            OSDMap file = Parse(document.KeywordsBytes);

            Assert.That(((OSDMap)file["constants"]).ContainsKey("IW_BRAND_NEW"), Is.True);
            Assert.That(((OSDMap)file["constants"]).ContainsKey("HAL_BRAND_NEW"), Is.True);
            Assert.That(((OSDMap)file["events"]).ContainsKey("brand_new"), Is.True, "an event the table has and the names table has not is still offered, with generic names");
        }

        [Test]
        public void TheFileIsBoundedAndIsWellFormedXml()
        {
            TestContext.Out.WriteLine("syntax file: " + LslSyntaxDocument.Current.KeywordsBytes.Length + " bytes, id " + LslSyntaxDocument.Current.SyntaxId);
            Assert.That(LslSyntaxDocument.Current.KeywordsBytes.Length, Is.LessThan(LslSyntaxDocument.MaxBytes));
            Assert.That(LslSyntaxDocument.Current.DefinitionsBytes.Length, Is.LessThan(LslSyntaxDocument.MaxBytes + 1024));
            Assert.That(() => Keywords(), Throws.Nothing, "a constant like <0.0,0.0,0.0> is escaped");
            Assert.That(((OSDMap)((OSDMap)Keywords()["constants"])["ZERO_VECTOR"])["value"].AsString(), Is.EqualTo("<0.0,0.0,0.0>"));
        }

        [Test]
        public void ScriptDefinitionsHoldsTheSameFileUnderItsViewerName()
        {
            OSDMap definitions = Parse(LslSyntaxDocument.Current.DefinitionsBytes);

            OSDMap files = (OSDMap)definitions["files"];
            Assert.That(files.Keys, Is.EquivalentTo(new[] { "lsl_keywords.xml" }), "no Lua file: the viewer keeps its own for a language the region leaves out");
            Assert.That(OSDParser.SerializeLLSDXmlString(files["lsl_keywords.xml"]), Is.EqualTo(OSDParser.SerializeLLSDXmlString(Keywords())));
        }

        // ---- the capability's own logic

        [Test]
        public void TheCapabilitiesAnswerTheCachedBytesAndAreRateLimitedPerAgent()
        {
            AgentRateLimiter limiter = new AgentRateLimiter();
            UUID agent = UUID.Random();
            LslSyntaxModule.LslSyntaxCaps caps = new LslSyntaxModule.LslSyntaxCaps(agent, limiter, LslSyntaxDocument.Current);

            LslSyntaxModule.LslSyntaxCaps.Reply syntax = caps.Syntax();
            Assert.That(syntax.Status, Is.EqualTo(200));
            Assert.That(syntax.Body, Is.SameAs(LslSyntaxDocument.Current.KeywordsXml), "no work per request");
            Assert.That(caps.Definitions().Body, Is.SameAs(LslSyntaxDocument.Current.DefinitionsXml));

            for (int i = 0; i < LslSyntaxModule.LslSyntaxCaps.RequestsPerMinute - 2; i++)
                Assert.That(caps.Syntax().Status, Is.EqualTo(200));
            Assert.That(caps.Syntax().Status, Is.EqualTo(429));
            Assert.That(new LslSyntaxModule.LslSyntaxCaps(UUID.Random(), limiter, LslSyntaxDocument.Current).Syntax().Status, Is.EqualTo(200), "another agent has a budget of its own");
        }
    }
}
