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
    /// The script editor's syntax file, <c>LSLSyntax</c> and <c>ScriptDefinitions</c> (<c>docs/script-editor-syntax.md</c>; Firestorm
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

        private static string Tooltip(OSDMap entry) { return entry.ContainsKey("tooltip") ? entry["tooltip"].AsString() : null; }

        private static string[] ArgumentTooltips(OSDMap entry)
        {
            return ((OSDArray)entry["arguments"]).Cast<OSDMap>().Select(a => Tooltip((OSDMap)a.Values.Single())).ToArray();
        }

        private static OSDMap Function(string name) { return (OSDMap)((OSDMap)Keywords()["functions"])[name]; }

        /// <summary>Whether Second Life's arguments for a name are Phlox's: the same count and every type the same.</summary>
        private static bool SameArguments(SecondLifeCallText text, VarType[] types)
        {
            types = types ?? new VarType[0];
            return text.Arguments.Length == types.Length && text.Arguments.Select(a => a.Type).SequenceEqual(types.Select(TypeName));
        }

        /// <summary>The argument names the file holds for a function: Second Life's where its arguments are Phlox's, otherwise Phlox's own.</summary>
        private static string[] ExpectedNames(FunctionSig sig)
        {
            if (SecondLifeLslText.Functions.TryGetValue(sig.FunctionName, out SecondLifeCallText text) && SameArguments(text, sig.ParamTypes))
                return text.Arguments.Select(a => a.Name).ToArray();
            return sig.ParamNames ?? new string[0];
        }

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
                if (!ArgumentNames(entry).SequenceEqual(ExpectedNames(sig)))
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
                Assert.That(ArgumentNames(entry), Is.EqualTo(ExpectedNames(Defaults.SystemMethods[name])), name);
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
                if (SecondLifeLslText.Events.TryGetValue(sig.FunctionName, out SecondLifeCallText second) && SameArguments(second, sig.ParamTypes))
                    Assert.That(ArgumentNames(entry), Is.EqualTo(second.Arguments.Select(a => a.Name)), sig.FunctionName + ": Second Life's names where its arguments are Phlox's");
                else
                    Assert.That(ArgumentNames(entry), Is.EqualTo(LslSyntaxDocument.EventArgumentNames[sig.FunctionName]), sig.FunctionName + ": Phlox's names where Second Life has none or other arguments");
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
        public void AnAliasKeepsItsOwnLineAndItsOriginalHasNoneOfSecondLifes()
        {
            OSDMap functions = (OSDMap)Keywords()["functions"];
            OSDMap constants = (OSDMap)Keywords()["constants"];

            Assert.That(Tooltip((OSDMap)functions["halGiveMoney"]), Is.EqualTo("Another name for iwGiveMoney: the same function."));
            Assert.That(Tooltip((OSDMap)functions["iwGiveMoney"]), Is.Null, "a name Second Life does not define has no tooltip");
            Assert.That(ArgumentTooltips((OSDMap)functions["halGiveMoney"]), Is.All.Null);
            foreach (ConstantSymbol constant in DefaultConstants.Constants.Values.Where(c => HalAliases.ForConstant(c.Name) != null))
                Assert.That(Tooltip((OSDMap)constants[HalAliases.ForConstant(constant.Name)]), Is.EqualTo("Another name for " + constant.Name + ": the same constant."), constant.Name);
        }

        // ---- Second Life's text for the names it defines

        [Test]
        public void ASecondLifeFunctionConstantAndEventEachCarryTheDefinitionsTooltip()
        {
            Assert.That(SecondLifeLslText.Functions["llSin"].Tooltip, Is.Not.Empty);
            Assert.That(SecondLifeTextOverrides.Functions.ContainsKey("llSin"), Is.False, "the test is of the generated text, not of Halcyon's words");
            Assert.That(Tooltip(Function("llSin")), Is.EqualTo(SecondLifeLslText.Functions["llSin"].Tooltip));

            OSDMap constants = (OSDMap)Keywords()["constants"];
            Assert.That(SecondLifeLslText.Constants["PI"], Is.Not.Empty);
            Assert.That(Tooltip((OSDMap)constants["PI"]), Is.EqualTo(SecondLifeLslText.Constants["PI"]));

            OSDMap events = (OSDMap)Keywords()["events"];
            Assert.That(SecondLifeLslText.Events["touch_start"].Tooltip, Is.Not.Empty);
            Assert.That(Tooltip((OSDMap)events["touch_start"]), Is.EqualTo(SecondLifeLslText.Events["touch_start"].Tooltip));
        }

        [Test]
        public void EveryNameSecondLifeDefinesAndHalcyonHasCarriesItsTooltipOrHalcyonsWordsForIt()
        {
            OSDMap functions = (OSDMap)Keywords()["functions"];
            OSDMap constants = (OSDMap)Keywords()["constants"];
            OSDMap events = (OSDMap)Keywords()["events"];
            List<string> problems = new List<string>();

            foreach (FunctionSig sig in Defaults.SystemMethods.Values)
            {
                string expected = SecondLifeTextOverrides.Functions.TryGetValue(sig.FunctionName, out string own) ? own : SecondLifeLslText.Functions.TryGetValue(sig.FunctionName, out SecondLifeCallText text) ? text.Tooltip : null;
                if (Tooltip((OSDMap)functions[sig.FunctionName]) != expected)
                    problems.Add("function " + sig.FunctionName);
            }
            foreach (ConstantSymbol constant in DefaultConstants.Constants.Values)
            {
                string expected = SecondLifeTextOverrides.Constants.TryGetValue(constant.Name, out string own) ? own : SecondLifeLslText.Constants.TryGetValue(constant.Name, out string text) ? text : null;
                if (Tooltip((OSDMap)constants[constant.Name]) != expected)
                    problems.Add("constant " + constant.Name);
            }
            foreach (FunctionSig sig in new SupportedEventList().All)
            {
                string expected = SecondLifeTextOverrides.Events.TryGetValue(sig.FunctionName, out string own) ? own : SecondLifeLslText.Events.TryGetValue(sig.FunctionName, out SecondLifeCallText text) ? text.Tooltip : null;
                if (Tooltip((OSDMap)events[sig.FunctionName]) != expected)
                    problems.Add("event " + sig.FunctionName);
            }

            Assert.That(problems, Is.Empty);
            Assert.That(Defaults.SystemMethods.Keys.Count(n => SecondLifeLslText.Functions.ContainsKey(n)), Is.GreaterThan(450), "most of Phlox's functions are Second Life's");
        }

        [Test]
        public void ArgumentNamesAndTooltipsAreSecondLifesWhereTheCountAndEveryTypeMatchPhloxs()
        {
            List<string> problems = new List<string>();
            int shared = 0;

            foreach (FunctionSig sig in Defaults.SystemMethods.Values.Where(s => SecondLifeLslText.Functions.ContainsKey(s.FunctionName)))
            {
                SecondLifeCallText text = SecondLifeLslText.Functions[sig.FunctionName];
                OSDMap entry = Function(sig.FunctionName);
                if (!SameArguments(text, sig.ParamTypes))
                {
                    problems.Add(sig.FunctionName + ": Phlox's types are not Second Life's");   // none today: the parity guard holds the signatures
                    continue;
                }
                shared++;
                for (int i = 0; i < text.Arguments.Length; i++)
                {
                    string expected = SecondLifeTextOverrides.Arguments.TryGetValue(sig.FunctionName + "." + text.Arguments[i].Name, out string own) ? own : text.Arguments[i].Tooltip;
                    if (ArgumentNames(entry)[i] != text.Arguments[i].Name || ArgumentTooltips(entry)[i] != expected)
                        problems.Add(sig.FunctionName + " argument " + i);
                }
            }

            Assert.That(problems, Is.Empty);
            Assert.That(shared, Is.GreaterThan(450));
        }

        [Test]
        public void AnEventsArgumentsCarrySecondLifesTooltipsOrHalcyonsWordsWhereTheCountAndEveryTypeMatchPhloxs()
        {
            OSDMap events = (OSDMap)Keywords()["events"];
            List<string> problems = new List<string>();
            int shared = 0;

            foreach (FunctionSig sig in new SupportedEventList().All.Where(s => SecondLifeLslText.Events.ContainsKey(s.FunctionName)))
            {
                SecondLifeCallText text = SecondLifeLslText.Events[sig.FunctionName];
                if (!SameArguments(text, sig.ParamTypes))
                    continue;
                shared++;
                OSDMap entry = (OSDMap)events[sig.FunctionName];
                for (int i = 0; i < text.Arguments.Length; i++)
                {
                    string expected = SecondLifeTextOverrides.Arguments.TryGetValue(sig.FunctionName + "." + text.Arguments[i].Name, out string own) ? own : text.Arguments[i].Tooltip;
                    if (ArgumentTooltips(entry)[i] != expected)
                        problems.Add(sig.FunctionName + " argument " + i);
                }
            }

            Assert.That(problems, Is.Empty);
            Assert.That(shared, Is.GreaterThan(30));

            OSDMap touch = (OSDMap)events["touch_start"];
            Assert.That(ArgumentTooltips(touch)[0], Is.Not.Empty.And.EqualTo(SecondLifeLslText.Events["touch_start"].Arguments[0].Tooltip), "the generated text where Halcyon has no words of its own");
            OSDMap money = (OSDMap)events["money"];
            int amount = System.Array.IndexOf(ArgumentNames(money), "amount");
            Assert.That(ArgumentTooltips(money)[amount], Is.EqualTo(SecondLifeTextOverrides.Arguments["money.amount"]), "an event argument's override wins");
        }

        [Test]
        public void ArgumentsThatAreNotPhloxsKeepPhloxsNamesAndNoArgumentTooltipWhileTheFunctionKeepsItsTooltip()
        {
            // llSin is llSin(float theta) in Second Life. The tables here give it another count, then another type: neither is Second Life's.
            Dictionary<string, FunctionSig> tables = new Dictionary<string, FunctionSig>(Defaults.SystemMethods)
            {
                ["llSin"] = new FunctionSig { FunctionName = "llSin", ReturnType = VarType.Float, ParamTypes = new[] { VarType.Float, VarType.Float }, ParamNames = new[] { "first", "second" }, TableIndex = Defaults.SystemMethods["llSin"].TableIndex },
                ["llCos"] = new FunctionSig { FunctionName = "llCos", ReturnType = VarType.Float, ParamTypes = new[] { VarType.Integer }, ParamNames = new[] { "ownName" }, TableIndex = Defaults.SystemMethods["llCos"].TableIndex },
            };

            OSDMap functions = (OSDMap)Parse(LslSyntaxDocument.Build(tables, DefaultConstants.Constants.Values, new SupportedEventList().All).KeywordsBytes)["functions"];

            Assert.That(ArgumentNames((OSDMap)functions["llSin"]), Is.EqualTo(new[] { "first", "second" }));
            Assert.That(ArgumentTooltips((OSDMap)functions["llSin"]), Is.All.Null);
            Assert.That(Tooltip((OSDMap)functions["llSin"]), Is.EqualTo(SecondLifeLslText.Functions["llSin"].Tooltip), "the function's own text does not depend on its arguments");
            Assert.That(ArgumentNames((OSDMap)functions["llCos"]), Is.EqualTo(new[] { "ownName" }));
            Assert.That(ArgumentTooltips((OSDMap)functions["llCos"]), Is.All.Null);
            Assert.That(ArgumentNames((OSDMap)functions["llTan"]), Is.EqualTo(SecondLifeLslText.Functions["llTan"].Arguments.Select(a => a.Name)), "an untouched function still has Second Life's");
        }

        [Test]
        public void AnArgumentTooltipIsWrittenOnTheArgumentWhereTheViewerReadsIt()
        {
            OSDMap argument = (OSDMap)((OSDMap)((OSDArray)Function("llSin")["arguments"]).Cast<OSDMap>().Single().Values.Single());

            Assert.That(argument["type"].AsString(), Is.EqualTo("float"));
            Assert.That(argument["tooltip"].AsString(), Is.EqualTo(SecondLifeLslText.Functions["llSin"].Arguments.Single().Tooltip));
        }

        [Test]
        public void NamesOnlyHalcyonHasHaveNoTooltipOtherThanAnAliasLine()
        {
            OSDMap file = Keywords();
            OSDMap functions = (OSDMap)file["functions"];
            OSDMap constants = (OSDMap)file["constants"];
            OSDMap events = (OSDMap)file["events"];
            HashSet<string> aliases = new HashSet<string>(Defaults.SystemMethods.Keys.Select(HalAliases.ForFunction).Where(a => a != null));
            HashSet<string> constantAliases = new HashSet<string>(DefaultConstants.Constants.Keys.Select(HalAliases.ForConstant).Where(a => a != null));

            string[] halcyonOnlyFunctions = Defaults.SystemMethods.Keys.Where(n => n.StartsWith("iw") || n.StartsWith("bot") || (n.Length > 3 && n.StartsWith("hal") && char.IsUpper(n[3]))).ToArray();
            Assert.That(halcyonOnlyFunctions.Length, Is.GreaterThan(50));
            foreach (string name in halcyonOnlyFunctions)
                Assert.That(SecondLifeLslText.Functions.ContainsKey(name), Is.False, name + " is Second Life's after all");
            foreach (string name in functions.Keys.Where(k => !SecondLifeLslText.Functions.ContainsKey(k)))
            {
                if (aliases.Contains(name))
                    Assert.That(Tooltip((OSDMap)functions[name]), Does.StartWith("Another name for "), name);
                else
                    Assert.That(Tooltip((OSDMap)functions[name]), Is.Null, name + ": Halcyon has no words for it");
            }

            string[] halcyonOnlyConstants = constants.Keys.Where(k => !SecondLifeLslText.Constants.ContainsKey(k) && !constantAliases.Contains(k)).ToArray();
            Assert.That(halcyonOnlyConstants, Is.Not.Empty, "the IW_ and BOT_ constants and the old names Second Life no longer has");
            foreach (string name in halcyonOnlyConstants)
                Assert.That(Tooltip((OSDMap)constants[name]), Is.Null, name);

            Assert.That(Tooltip((OSDMap)events["bot_update"]), Is.Null, "an event of Halcyon's own");
            Assert.That(ArgumentTooltips((OSDMap)events["bot_update"]), Is.All.Null);
        }

        // ---- Halcyon's own words where Second Life's text is untrue here

        [Test]
        public void AnOverrideWinsOverTheGeneratedTextAndOnlyForANameSecondLifeDefinesAndTheEditorShows()
        {
            OSDMap file = Keywords();
            Assert.That(SecondLifeTextOverrides.Functions, Is.Not.Empty);

            foreach (KeyValuePair<string, string> o in SecondLifeTextOverrides.Functions)
            {
                Assert.That(SecondLifeLslText.Functions.ContainsKey(o.Key), Is.True, o.Key + ": a name Second Life does not define has no text to override");
                Assert.That(Defaults.SystemMethods.ContainsKey(o.Key), Is.True, o.Key + ": the editor does not show it");
                Assert.That(o.Value, Is.Not.EqualTo(SecondLifeLslText.Functions[o.Key].Tooltip), o.Key + ": an override that says what Second Life says is no override");
                Assert.That(Tooltip(Function(o.Key)), Is.EqualTo(o.Value), o.Key);
            }
            foreach (KeyValuePair<string, string> o in SecondLifeTextOverrides.Constants)
            {
                Assert.That(SecondLifeLslText.Constants.ContainsKey(o.Key), Is.True, o.Key);
                Assert.That(DefaultConstants.Constants.ContainsKey(o.Key), Is.True, o.Key + ": the editor does not show it");
                Assert.That(o.Value, Is.Not.EqualTo(SecondLifeLslText.Constants[o.Key]), o.Key);
                Assert.That(Tooltip((OSDMap)((OSDMap)file["constants"])[o.Key]), Is.EqualTo(o.Value), o.Key);
            }
            foreach (KeyValuePair<string, string> o in SecondLifeTextOverrides.Events)
            {
                Assert.That(SecondLifeLslText.Events.ContainsKey(o.Key), Is.True, o.Key);
                Assert.That(new SupportedEventList().All.Any(e => e.FunctionName == o.Key), Is.True, o.Key + ": the editor does not show it");
                Assert.That(o.Value, Is.Not.EqualTo(SecondLifeLslText.Events[o.Key].Tooltip), o.Key);
                Assert.That(Tooltip((OSDMap)((OSDMap)file["events"])[o.Key]), Is.EqualTo(o.Value), o.Key);
            }
            foreach (KeyValuePair<string, string> o in SecondLifeTextOverrides.Arguments)
            {
                string[] parts = o.Key.Split('.');
                SecondLifeCallText text = SecondLifeLslText.Functions.TryGetValue(parts[0], out SecondLifeCallText f) ? f : SecondLifeLslText.Events[parts[0]];
                SecondLifeArgumentText argument = text.Arguments.Single(a => a.Name == parts[1]);
                Assert.That(o.Value, Is.Not.EqualTo(argument.Tooltip), o.Key);
            }
        }

        [Test]
        public void AnOverrideNamesWhatHalcyonDoesAndNothingOfSecondLifeOrLindenLab()
        {
            IEnumerable<KeyValuePair<string, string>> all = SecondLifeTextOverrides.Functions.Concat(SecondLifeTextOverrides.Constants).Concat(SecondLifeTextOverrides.Events).Concat(SecondLifeTextOverrides.Arguments);

            foreach (KeyValuePair<string, string> o in all)
            {
                string text = o.Value.Replace("llTransferLindenDollars", string.Empty);   // the function's own name
                Assert.That(text, Does.Not.Contain("L$").And.Not.Contain("Linden").And.Not.Contain("Mono").And.Not.Contain("LSO").And.Not.Contain("Second Life").And.Not.Contain("Pacific"), o.Key);
                Assert.That(o.Value, Does.EndWith(".").And.Not.Contain("\n"), o.Key + ": a sentence, no line break");
            }
        }

        [Test]
        public void TheOverridesHoldTheLimitsHalcyonEnforces()
        {
            Assert.That(SecondLifeTextOverrides.Functions["llGetUsedMemory"], Does.Contain(Halcyon.Phlox.VM.MemoryInfo.MAX_MEMORY.ToString()));
            Assert.That(SecondLifeTextOverrides.Functions["llSetMemoryLimit"], Does.Contain(Halcyon.Phlox.VM.MemoryInfo.MAX_MEMORY.ToString()));
            Assert.That(SecondLifeTextOverrides.Arguments["llSetMemoryLimit.limit"], Does.Contain(Halcyon.Phlox.VM.MemoryInfo.MAX_MEMORY.ToString()));
            Assert.That(SecondLifeTextOverrides.Constants["OBJECT_SCRIPT_MEMORY"], Does.Contain(Halcyon.Phlox.VM.MemoryInfo.MAX_MEMORY.ToString()));
            Assert.That(SecondLifeTextOverrides.Functions["llMinEventDelay"], Does.Contain(((int)MinEventDelay.MaxSeconds).ToString()));
        }

        [Test]
        public void TheConstantOverridesHoldTheLimitsHalcyonEnforces()
        {
            System.Func<float, string> figure = v => v.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
            System.Func<string, string> text = name => SecondLifeTextOverrides.Constants[name];

            Assert.That(text("STATUS_SANDBOX"), Does.Contain(figure(Halcyon.Region.Framework.Scenes.SceneObjectGroup.SandboxRadius) + " meters"));
            Assert.That(text("HTTP_USER_AGENT"), Does.Contain(Halcyon.Region.CoreModules.Scripting.HttpRequest.HttpRequestOptions.MaxUserAgentLength.ToString()));
            Assert.That(text("DENSITY"), Does.Contain(figure(Halcyon.Physics.Material.MIN_DENSITY)).And.Contain(figure(Halcyon.Physics.Material.MAX_DENSITY)));

            // The vehicle ranges are the clamps the physics layer applies to what a script sets.
            Halcyon.Physics.Manager.Vehicle.FloatParams buoyancy = Halcyon.Physics.Manager.Vehicle.FloatParams.VehicleBuoyancy;
            string low = figure(Halcyon.Physics.Vehicle.VehicleDynamics.ClampFloatParam(buoyancy, -1000f)), high = figure(Halcyon.Physics.Vehicle.VehicleDynamics.ClampFloatParam(buoyancy, 1000f));
            Assert.That(text("VEHICLE_BUOYANCY"), Does.Contain("range " + low + " to " + high));
            string shortest = figure(Halcyon.Physics.Vehicle.VehicleLimits.MinPhysicsTimestep), longest = figure(Halcyon.Physics.Vehicle.VehicleLimits.MaxTimescale);
            Assert.That(text("VEHICLE_LINEAR_FRICTION_TIMESCALE"), Does.Contain(shortest).And.Contain(longest));
            Assert.That(text("VEHICLE_ANGULAR_FRICTION_TIMESCALE"), Does.Contain(shortest).And.Contain(longest));
            Assert.That(text("VEHICLE_LINEAR_MOTOR_DIRECTION"), Does.Contain(figure(Halcyon.Physics.Vehicle.VehicleLimits.MaxLinearVelocity) + " m/s"));
        }

        [Test]
        public void NoTooltipGivesSecondLifesMailHostOrItsEnvironmentClock()
        {
            string file = LslSyntaxDocument.Current.KeywordsXml;
            Assert.That(file.Contains("lsl.secondlife.com"), Is.False, "an object's mail address is at the mail domain the region's operator sets");
            Assert.That(Tooltip(Function("llEmail")), Does.Contain("operator"));
            Assert.That(Tooltip(Function("llGetNextEmail")), Does.Contain("operator"));
            Assert.That(Tooltip(Function("llGetTimeOfDay")), Does.Not.Contain("parcel").And.Contain("14400"), "the region host's clock taken modulo four hours, not the parcel's environment");
        }

        [Test]
        public void ScriptedSittingNeedsTheAvatarsPermissionAndNoExperience()
        {
            string text = Tooltip(Function("llSitOnLink"));

            Assert.That(text, Does.Contain("HAL_PERMISSION_FORCE_SIT"));
            Assert.That(text, Does.Not.Contain("experience"), "ADR scripting/0008: an avatar's own permission stands in for Second Life's experience");
            Assert.That(ConstantTooltip("PRIM_ALLOW_UNSIT"), Does.Not.Contain("valid experience"));
            Assert.That(ConstantTooltip("PRIM_SCRIPTED_SIT_ONLY"), Does.Not.Contain("experience-enabled"));
        }

        private static string ConstantTooltip(string name) { return Tooltip((OSDMap)((OSDMap)Keywords()["constants"])[name]); }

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
