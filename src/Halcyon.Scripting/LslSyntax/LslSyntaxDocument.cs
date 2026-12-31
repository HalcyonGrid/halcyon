// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Halcyon.Phlox.Compiler;
using Halcyon.Phlox.Types;
using LibreMetaverse;

namespace Halcyon.Scripting.LslSyntax
{
    /// <summary>
    /// The script editor's keyword and tooltip file (<c>docs/script-editor-syntax.md</c>), <b>generated from Phlox's own tables</b>: every function in
    /// <see cref="Defaults.SystemMethods"/>, every constant in <see cref="DefaultConstants.Constants"/> and every event of <see cref="SupportedEventList"/>, with the <c>hal*</c> and <c>HAL_*</c> aliases the
    /// compiler accepts (ADR phlox/0010), so the editor colours and completes what Halcyon compiles and nothing it would reject. The format is the viewer's (Firestorm <c>llsyntaxid.cpp</c>,
    /// <c>llkeywords.cpp</c>: schema version 2, the groups <c>functions</c>, <c>constants</c>, <c>events</c>, <c>controls</c> and <c>types</c>).
    /// <para>
    /// <b>Deterministic:</b> the file is written by hand in one fixed order (names sorted ordinally, fields in a fixed order), not by walking a dictionary, so the same tables always give the same bytes.
    /// <b>Keyed by its content:</b> <see cref="SyntaxId"/> is the first 16 bytes of the SHA-256 of the file, which the viewer keeps a copy of per id (<c>LSLSyntaxId</c> in the simulator features), so a change
    /// to the tables is a new id and every viewer fetches the new file. <b>Built once</b> (<see cref="Current"/>), bounded (<see cref="MaxBytes"/>), and answered from the cached text.
    /// </para>
    /// <para>
    /// <b>What it says and what it does not.</b> Name, return type and argument types come from the tables. For a name Second Life defines the file also carries Second Life's tooltip
    /// (<c>SecondLifeLslText</c>, generated from Linden Research's <c>lsl_definitions.yaml</c>) or, where that text is untrue of Halcyon, Halcyon's own words (<c>SecondLifeTextOverrides</c>).
    /// A function's or event's argument names and argument tooltips are Second Life's only where the argument count and every argument type are Phlox's; otherwise they are Phlox's names and no argument tooltip.
    /// A name only Halcyon has (<c>iw*</c>, <c>bot*</c>, <c>hal*</c> and the constants Second Life lacks) has no tooltip, except an alias, which says what it is the alias of; the control words and types have a line of our own.
    /// Halcyon has no energy and no sleep time per function, so <c>energy</c> is negative (the viewer then leaves the line out) and <c>sleep</c> is absent; no function is marked deprecated.
    /// The god functions are marked <c>god-mode</c> as the engine gates them.
    /// </para>
    /// </summary>
    public sealed class LslSyntaxDocument
    {
        /// <summary>The viewer's <c>LLSD_SYNTAX_LSL_VERSION_EXPECTED</c>: the schema of the file, not its content.</summary>
        public const int SchemaVersion = 2;

        /// <summary>The largest file built (the file for the tables of the day is about 670 KB, under two thirds of it); a table that outgrows it fails the build, which the tests run.</summary>
        public const int MaxBytes = 1024 * 1024;

        /// <summary>The name the viewer keeps the file under, in <c>ScriptDefinitions</c> (<c>FILENAME_INTERNAL_LSL</c>).</summary>
        public const string FileName = "lsl_keywords.xml";

        /// <summary>
        /// The functions the engine gates as god functions (<c>LSLSystemAPI.GodFunctionsAllowed</c>: the engine setting and the owner's god level): the viewer colours them differently.
        /// </summary>
        public static readonly IReadOnlyCollection<string> GodModeFunctions = new[] { "llGodLikeRezObject", "llSetInventoryPermMask", "llSetObjectPermMask" };

        /// <summary>
        /// The names of the arguments of each event: the event table has the types only, and the editor shows names. They are the LSL names every script author knows. An event the table has and this does not
        /// is still offered, with generic names; <c>LslSyntaxDocumentTests</c> fails until it is added here.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string[]> EventArgumentNames = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["at_rot_target"] = new[] { "tnum", "targetrot", "ourrot" },
            ["at_target"] = new[] { "tnum", "targetpos", "ourpos" },
            ["attach"] = new[] { "id" },
            ["bot_update"] = new[] { "bot_id", "flag", "parameters" },
            ["changed"] = new[] { "change" },
            ["collision"] = new[] { "num_detected" },
            ["collision_end"] = new[] { "num_detected" },
            ["collision_start"] = new[] { "num_detected" },
            ["control"] = new[] { "id", "level", "edge" },
            ["dataserver"] = new[] { "queryid", "data" },
            ["email"] = new[] { "time", "address", "subj", "message", "num_left" },
            ["final_damage"] = new[] { "num_detected" },
            ["game_control"] = new[] { "id", "button_levels", "axes" },
            ["http_request"] = new[] { "request_id", "method", "body" },
            ["http_response"] = new[] { "request_id", "status", "metadata", "body" },
            ["land_collision"] = new[] { "pos" },
            ["land_collision_end"] = new[] { "pos" },
            ["land_collision_start"] = new[] { "pos" },
            ["link_message"] = new[] { "sender_num", "num", "str", "id" },
            ["linkset_data"] = new[] { "action", "name", "value" },
            ["listen"] = new[] { "channel", "name", "id", "message" },
            ["money"] = new[] { "id", "amount" },
            ["moving_end"] = new string[0],
            ["moving_start"] = new string[0],
            ["no_sensor"] = new string[0],
            ["not_at_rot_target"] = new string[0],
            ["not_at_target"] = new string[0],
            ["object_rez"] = new[] { "id" },
            ["on_damage"] = new[] { "num_detected" },
            ["on_death"] = new string[0],
            ["on_rez"] = new[] { "start_param" },
            ["remote_data"] = new[] { "event_type", "channel", "message_id", "sender", "idata", "sdata" },
            ["run_time_permissions"] = new[] { "perm" },
            ["sensor"] = new[] { "num_detected" },
            ["state_entry"] = new string[0],
            ["state_exit"] = new string[0],
            ["timer"] = new string[0],
            ["touch"] = new[] { "num_detected" },
            ["touch_end"] = new[] { "num_detected" },
            ["touch_start"] = new[] { "num_detected" },
            ["transaction_result"] = new[] { "id", "success", "data" },
        };

        // Our own words, a line each: the viewer shows them as the tooltip of the keyword.
        private static readonly (string Name, string Tooltip)[] Controls =
        {
            ("default", "The state a script starts in."),
            ("do", "do { ... } while (condition); runs the block, then again while the condition holds."),
            ("else", "The other branch of an if."),
            ("for", "for (initializer; condition; step) { ... } a counted loop."),
            ("if", "if (condition) { ... } runs the block when the condition is not zero."),
            ("jump", "jump label; goes to the label written @label;"),
            ("return", "Leaves the current event or function, with a value from a function."),
            ("state", "state name; changes the script to another state."),
            ("while", "while (condition) { ... } runs the block while the condition holds."),
        };

        private static readonly (string Name, string Tooltip)[] Types =
        {
            ("float", "A 32-bit floating point number."),
            ("integer", "A 32-bit signed integer."),
            ("key", "A UUID: the id of an avatar, object, asset or request."),
            ("list", "An ordered list of integers, floats, strings, keys, vectors and rotations."),
            ("rotation", "A quaternion, written <x, y, z, s>."),
            ("string", "Text."),
            ("vector", "Three floats, written <x, y, z>."),
        };

        private static readonly Lazy<LslSyntaxDocument> s_current = new Lazy<LslSyntaxDocument>(BuildFromTables, LazyThreadSafetyMode.ExecutionAndPublication);

        /// <summary>The file for Phlox's tables as they are: built the first time it is asked for and kept.</summary>
        public static LslSyntaxDocument Current { get { return s_current.Value; } }

        /// <summary>The file as a viewer reads it from <c>LSLSyntax</c>: LLSD XML, one map.</summary>
        public string KeywordsXml { get; }

        /// <summary>The answer of <c>ScriptDefinitions</c>: <c>{ files: { "lsl_keywords.xml": the same map } }</c>.</summary>
        public string DefinitionsXml { get; }

        public byte[] KeywordsBytes { get; }

        public byte[] DefinitionsBytes { get; }

        /// <summary>The id the simulator features carry as <c>LSLSyntaxId</c>: the first 16 bytes of the SHA-256 of <see cref="KeywordsBytes"/>.</summary>
        public UUID SyntaxId { get; }

        private LslSyntaxDocument(string keywords, string definitions)
        {
            KeywordsXml = keywords;
            DefinitionsXml = definitions;
            KeywordsBytes = new UTF8Encoding(false).GetBytes(keywords);
            DefinitionsBytes = new UTF8Encoding(false).GetBytes(definitions);
            if (KeywordsBytes.Length > MaxBytes)
                throw new InvalidOperationException("The script editor's syntax file is larger than " + MaxBytes + " bytes.");
            SyntaxId = new UUID(SHA256.HashData(KeywordsBytes), 0);
        }

        /// <summary>A new file for Phlox's tables as they are (what <see cref="Current"/> keeps).</summary>
        public static LslSyntaxDocument BuildFromTables()
        {
            return Build(Defaults.SystemMethods, DefaultConstants.Constants.Values, new SupportedEventList().All);
        }

        /// <summary>The file for the given tables. Public for the tests, which hold a table with one more entry to the file.</summary>
        /// <summary>
        /// A constant's value as the file shows it: the file is XML, which cannot carry a control character (NAK, U+0015, is one), so one is written as <c>\xNN</c>; the value the compiler uses is not changed.
        /// </summary>
        private static string DisplayValue(string value)
        {
            if (value == null || value.All(c => c >= ' ' || c == '\t' || c == '\n' || c == '\r'))
                return value;
            System.Text.StringBuilder shown = new System.Text.StringBuilder(value.Length + 4);
            foreach (char c in value)
            {
                if (c < ' ' && c != '\t' && c != '\n' && c != '\r')
                    shown.Append("\\x").Append(((int)c).ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
                else
                    shown.Append(c);
            }
            return shown.ToString();
        }

        public static LslSyntaxDocument Build(IReadOnlyDictionary<string, FunctionSig> functions, IEnumerable<ConstantSymbol> constants, IEnumerable<FunctionSig> events)
        {
            // Every name with what it is. Sorted ordinally: the order of the file does not depend on the order of any table or dictionary.
            SortedDictionary<string, string> constantEntries = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (ConstantSymbol constant in constants)
            {
                string type = constant.Type.Name;
                string tooltip = SecondLifeConstantTooltip(constant.Name);
                constantEntries[constant.Name] = tooltip == null
                    ? Entry(("type", Text(type)), ("value", Text(DisplayValue(constant.ConstValue))))
                    : Entry(("tooltip", Text(tooltip)), ("type", Text(type)), ("value", Text(DisplayValue(constant.ConstValue))));
                string alias = HalAliases.ForConstant(constant.Name);
                if (alias != null)
                    constantEntries[alias] = Entry(("tooltip", Text("Another name for " + constant.Name + ": the same constant.")), ("type", Text(type)), ("value", Text(DisplayValue(constant.ConstValue))));
            }

            SortedDictionary<string, string> functionEntries = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (FunctionSig sig in functions.Values)
            {
                functionEntries[sig.FunctionName] = FunctionEntry(sig, SecondLifeCall(sig, SecondLifeLslText.Functions, SecondLifeTextOverrides.Functions));
                string alias = HalAliases.ForFunction(sig.FunctionName);
                if (alias != null)
                    functionEntries[alias] = FunctionEntry(sig, new ResolvedText("Another name for " + sig.FunctionName + ": the same function.", null));
            }

            SortedDictionary<string, string> eventEntries = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (FunctionSig sig in events)
            {
                ResolvedText text = SecondLifeCall(sig, SecondLifeLslText.Events, SecondLifeTextOverrides.Events);
                string[] names = text.Arguments != null ? text.Arguments.Select(a => a.Name).ToArray() : EventNames(sig);
                eventEntries[sig.FunctionName] = text.Tooltip == null
                    ? Entry(("arguments", Arguments(sig.ParamTypes, names, text.Arguments)))
                    : Entry(("arguments", Arguments(sig.ParamTypes, names, text.Arguments)), ("tooltip", Text(text.Tooltip)));
            }

            StringBuilder map = new StringBuilder(MaxBytes / 4);
            map.Append("<map>");
            Group(map, "constants", constantEntries);
            Group(map, "controls", Controls.OrderBy(c => c.Name, StringComparer.Ordinal).ToDictionary(c => c.Name, c => Entry(("tooltip", Text(c.Tooltip))), StringComparer.Ordinal));
            Group(map, "events", eventEntries);
            Group(map, "functions", functionEntries);
            map.Append("<key>llsd-lsl-syntax-version</key><integer>").Append(SchemaVersion.ToString(CultureInfo.InvariantCulture)).Append("</integer>");
            Group(map, "types", Types.OrderBy(t => t.Name, StringComparer.Ordinal).ToDictionary(t => t.Name, t => Entry(("tooltip", Text(t.Tooltip))), StringComparer.Ordinal));
            map.Append("</map>");

            string body = map.ToString();
            return new LslSyntaxDocument(
                "<?xml version=\"1.0\" ?><llsd>" + body + "</llsd>",
                "<?xml version=\"1.0\" ?><llsd><map><key>files</key><map><key>" + FileName + "</key>" + body + "</map></map></llsd>");
        }

        private static string[] EventNames(FunctionSig sig)
        {
            if (EventArgumentNames.TryGetValue(sig.FunctionName, out string[] names) && names.Length == sig.ParamTypes.Length)
                return names;
            return Enumerable.Range(1, sig.ParamTypes.Length).Select(i => "arg" + i.ToString(CultureInfo.InvariantCulture)).ToArray();
        }

        /// <summary>
        /// What Second Life's definitions give a function or event of the tables, with Halcyon's own wording where it has one: the tooltip (null when there is none) and, only when the argument count and every argument type
        /// are Phlox's, Second Life's arguments (their names and tooltips); otherwise <see cref="Arguments"/> is null and the file keeps Phlox's names with no argument tooltip.
        /// </summary>
        private sealed class ResolvedText
        {
            public ResolvedText(string tooltip, SecondLifeArgumentText[] arguments)
            {
                Tooltip = tooltip;
                Arguments = arguments;
            }

            public string Tooltip { get; }

            public SecondLifeArgumentText[] Arguments { get; }
        }

        private static ResolvedText SecondLifeCall(FunctionSig sig, IReadOnlyDictionary<string, SecondLifeCallText> data, IReadOnlyDictionary<string, string> overrides)
        {
            if (!data.TryGetValue(sig.FunctionName, out SecondLifeCallText text))
                return new ResolvedText(null, null);   // a name only Halcyon has: no tooltip
            string tooltip = overrides.TryGetValue(sig.FunctionName, out string own) ? own : text.Tooltip;
            VarType[] types = sig.ParamTypes ?? new VarType[0];
            bool sameArguments = text.Arguments.Length == types.Length;
            for (int i = 0; sameArguments && i < types.Length; i++)
                sameArguments = string.Equals(text.Arguments[i].Type, types[i].ToString(), StringComparison.OrdinalIgnoreCase);
            return new ResolvedText(tooltip, sameArguments ? text.Arguments.Select(a => ArgumentOverride(sig.FunctionName, a)).ToArray() : null);
        }

        private static SecondLifeArgumentText ArgumentOverride(string owner, SecondLifeArgumentText argument)
        {
            return SecondLifeTextOverrides.Arguments.TryGetValue(owner + "." + argument.Name, out string own) ? new SecondLifeArgumentText(argument.Name, argument.Type, own) : argument;
        }

        private static string SecondLifeConstantTooltip(string name)
        {
            if (SecondLifeTextOverrides.Constants.TryGetValue(name, out string own))
                return own;
            return SecondLifeLslText.Constants.TryGetValue(name, out string tooltip) ? tooltip : null;
        }

        private static string FunctionEntry(FunctionSig sig, ResolvedText text)
        {
            string[] names = text.Arguments != null ? text.Arguments.Select(a => a.Name).ToArray() : sig.ParamNames ?? new string[0];
            string tooltip = text.Tooltip;
            List<(string, string)> fields = new List<(string, string)>
            {
                ("arguments", Arguments(sig.ParamTypes ?? new VarType[0], names, text.Arguments)),
                ("energy", "<real>-1</real>"),   // Halcyon has no energy: a negative one is left out of the tooltip by the viewer
            };
            if (GodModeFunctions.Contains(sig.FunctionName))
                fields.Add(("god-mode", "<boolean>true</boolean>"));
            fields.Add(("return", Text(sig.ReturnType.ToString().ToLowerInvariant())));
            if (tooltip != null)
                fields.Add(("tooltip", Text(tooltip)));
            return Entry(fields.ToArray());
        }

        // The viewer reads each argument as a one-key map: name -> { type, tooltip }, the tooltip only where Second Life's arguments are Phlox's.
        private static string Arguments(VarType[] types, string[] names, SecondLifeArgumentText[] second)
        {
            StringBuilder arguments = new StringBuilder("<array>");
            for (int i = 0; i < types.Length; i++)
            {
                string name = i < names.Length ? names[i] : "arg" + (i + 1).ToString(CultureInfo.InvariantCulture);
                arguments.Append("<map><key>").Append(Escape(name)).Append("</key><map><key>type</key>")
                         .Append(Text(types[i].ToString().ToLowerInvariant()));
                if (second != null && second[i].Tooltip != null)
                    arguments.Append("<key>tooltip</key>").Append(Text(second[i].Tooltip));
                arguments.Append("</map></map>");
            }
            return arguments.Append("</array>").ToString();
        }

        private static string Entry(params (string Key, string Value)[] fields)
        {
            StringBuilder entry = new StringBuilder("<map>");
            foreach ((string key, string value) in fields)
                entry.Append("<key>").Append(key).Append("</key>").Append(value);
            return entry.Append("</map>").ToString();
        }

        private static void Group(StringBuilder map, string name, IDictionary<string, string> entries)
        {
            map.Append("<key>").Append(name).Append("</key><map>");
            foreach (KeyValuePair<string, string> entry in entries.OrderBy(e => e.Key, StringComparer.Ordinal))
                map.Append("<key>").Append(Escape(entry.Key)).Append("</key>").Append(entry.Value);
            map.Append("</map>");
        }

        private static string Text(string value) { return "<string>" + Escape(value) + "</string>"; }

        private static string Escape(string value)
        {
            return (value ?? string.Empty).Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        }
    }
}
