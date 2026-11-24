// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Halcyon.Scripting.Shared.ScriptBase;
using LSL_List = Halcyon.Phlox.Types.LSLList;
using LSL_Rotation = LibreMetaverse.Quaternion;
using LSL_Vector = LibreMetaverse.Vector3;

namespace Halcyon.Scripting
{
    /// <summary>
    /// The LSL JSON functions: <c>llJson2List</c>, <c>llJsonGetValue</c>, <c>llJsonSetValue</c>, <c>llJsonValueType</c> and
    /// <c>llList2Json</c>. Forgiving of what a script gives them and strict in what they write: ADR scripting/0001 and its
    /// amendment of 2026-11-23, and docs/lsl-json.md for the script author. The reader and writer are <see cref="LslJson"/>.
    /// </summary>
    public partial class LSLSystemAPI
    {
        private string StripOneBOM(string str, ref bool stripped)
        {
            stripped = true;

                 if (str.StartsWith("\xFF\xFE\x00\x00", StringComparison.Ordinal)) return str.Substring(4);
            else if (str.StartsWith("\x00\x00\xFF\xFF", StringComparison.Ordinal)) return str.Substring(4);
            else if (str.StartsWith("\xEF\xBB\xBF", StringComparison.Ordinal)) return str.Substring(3);
            else if (str.StartsWith("\xFF\xFE", StringComparison.Ordinal)) return str.Substring(2);
            else if (str.StartsWith("\xFE\xFF", StringComparison.Ordinal)) return str.Substring(2);

            stripped = false;
            return str;
        }

        private string StripBOM(string str)
        {
            bool stripped = false;
            do
            {
                str = StripOneBOM(str, ref stripped);
            } while (stripped);
            return str;
        }

        // The text llJsonGetValue and llJsonSetValue give back for a value: JSON_TRUE, JSON_FALSE and JSON_NULL for those three,
        // the value of a string, the text of a number as it was written, and for an array or object its text as written when
        // that is strict JSON and strict JSON otherwise.
        private static string JsonNodeToValueText(JsonNode node)
        {
            switch (node.Kind)
            {
                case JsonKind.Boolean:
                    return node.Bool ? ScriptBaseClass.JSON_TRUE : ScriptBaseClass.JSON_FALSE;
                case JsonKind.Integer:
                case JsonKind.Real:
                    return node.Text;
                case JsonKind.String:
                    return node.Text;
                case JsonKind.Array:
                case JsonKind.Object:
                    return LslJson.Text(node);
                default:
                    return ScriptBaseClass.JSON_NULL;
            }
        }

        public string llJsonGetValue(string json, LSL_List specifiers)
        {
            json = StripBOM(json);
            try
            {
                JsonNode o = LslJson.Parse(json);
                if (o == null) return ScriptBaseClass.JSON_INVALID;
                JsonNode specVal = JsonGetSpecific(o, specifiers, 0);
                if (specVal == null) return ScriptBaseClass.JSON_INVALID;
                return JsonNodeToValueText(specVal);
            }
            catch (Exception)
            {
                return ScriptBaseClass.JSON_INVALID;
            }
        }

        public LSL_List llJson2List(string text)
        {
            text = StripBOM(text);
            try
            {
                // Special case an empty string as meaning empty list
                if (String.IsNullOrEmpty(text))
                    return new LSL_List();
                JsonNode o = DetectJson(text);
                if (o == null)
                {
                    if (LslJson.Trim(text).Length == 0)
                        return new LSL_List(); // blank, as Second Life does
                    o = LslJson.StringValue(text);  // interpret non-json as a string
                }
                return JsonNode2List(o);
            }
            catch (Exception)
            {
                return new LSL_List(ScriptBaseClass.JSON_INVALID);
            }
        }

        private LSL_List JsonNode2List(JsonNode node)
        {
            switch (node.Kind)
            {
                case JsonKind.Integer:
                    return new LSL_List(node.Int);
                case JsonKind.Boolean:
                    return new LSL_List(node.Bool ? ScriptBaseClass.JSON_TRUE : ScriptBaseClass.JSON_FALSE);
                case JsonKind.Real:
                    return new LSL_List((float)node.Real);
                case JsonKind.String:
                    return new LSL_List(node.Text);
                case JsonKind.Null:
                    return new LSL_List(ScriptBaseClass.JSON_NULL);
                case JsonKind.Array:
                {
                    // JSON arrays are stored in LSL lists as strings
                    List<object> resp = new List<object>();
                    foreach (JsonNode o in node.Items)
                        resp.Add(JsonNode2ListElement(o));
                    return new LSL_List(resp);
                }
                case JsonKind.Object:
                {
                    // JSON objects are stored in LSL lists as strings
                    List<object> resp = new List<object>();
                    foreach (KeyValuePair<string, JsonNode> o in node.Members)
                    {
                        resp.Add(o.Key);
                        resp.Add(JsonNode2ListElement(o.Value));
                    }
                    return new LSL_List(resp);
                }
            }

            throw new Exception(ScriptBaseClass.JSON_INVALID);
        }

        // The list element for a member of a JSON array or object: scalars become LSL values, and a nested
        // array or object becomes its JSON text.
        private object JsonNode2ListElement(JsonNode node)
        {
            switch (node.Kind)
            {
                case JsonKind.Integer:
                    return node.Int;
                case JsonKind.Boolean:
                    return node.Bool ? ScriptBaseClass.JSON_TRUE : ScriptBaseClass.JSON_FALSE;
                case JsonKind.Real:
                    return (float)node.Real;
                case JsonKind.String:
                    return node.Text;
                case JsonKind.Null:
                    return ScriptBaseClass.JSON_NULL;
                case JsonKind.Array:
                case JsonKind.Object:
                    return LslJson.Text(node);
            }

            throw new Exception(ScriptBaseClass.JSON_INVALID);
        }

        public string llList2Json(string type, LSL_List values)
        {
            try
            {
                if (type == ScriptBaseClass.JSON_ARRAY)
                {
                    JsonNode array = JsonNode.NewArray();
                    foreach (object o in values.Data)
                    {
                        array.Items.Add(ListToJson(o));
                    }
                    return LslJson.Serialize(array);
                }
                else if (type == ScriptBaseClass.JSON_OBJECT)
                {
                    JsonNode map = JsonNode.NewObject();
                    for (int i = 0; i < values.Data.Length; i += 2)
                    {
                        if (!(values.Data[i] is string))
                            return ScriptBaseClass.JSON_INVALID;
                        if (i + 1 >= values.Data.Length)
                            return ScriptBaseClass.JSON_INVALID;
                        map.SetMember((string)values.Data[i], ListToJson(values.Data[i + 1])); // a repeated key: the last value wins, once
                    }
                    return LslJson.Serialize(map);
                }
                return ScriptBaseClass.JSON_INVALID;
            }
            catch (Exception)
            {
                return ScriptBaseClass.JSON_INVALID;
            }
        }

        // Reads text that is JSON, or one of the JSON_TRUE/JSON_FALSE/JSON_NULL constants; returns null for JSON_INVALID cases.
        private JsonNode DetectJson(string orig)
        {
            if (orig == ScriptBaseClass.JSON_FALSE)
                return JsonNode.Boolean(false);

            if (orig == ScriptBaseClass.JSON_TRUE)
                return JsonNode.Boolean(true);

            if (orig == ScriptBaseClass.JSON_NULL)
                return JsonNode.Null();

            try
            {
                return LslJson.Parse(orig); // null for empty text
            }
            catch (LslJsonException)
            {
                return null; // JSON strings must be quoted (LL testcase expects JSON_INVALID)
            }
        }

        // A float as llList2Json writes it: six decimals, as LSL prints one. NaN and the infinities have no JSON form: null.
        private static JsonNode FloatToJson(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value))
                return JsonNode.Null();
            return new JsonNode { Kind = JsonKind.Real, Real = value, Text = LslJson.SixDecimals(value) };
        }

        private static string SixDecimals(float value)
        {
            return float.IsNaN(value) || float.IsInfinity(value)
                ? value.ToString(CultureInfo.InvariantCulture)
                : LslJson.SixDecimals(value);
        }

        private JsonNode ListToJson(object o)
        {
            if (o is float)
                return FloatToJson((float)o);

            if (o is int)
                return JsonNode.FromInt((int)o);

            if (o is LSL_Rotation)
            {
                LSL_Rotation r = (LSL_Rotation)o;
                return JsonNode.String("<" + SixDecimals(r.X) + ", " + SixDecimals(r.Y) + ", " + SixDecimals(r.Z) + ", " + SixDecimals(r.W) + ">");
            }

            if (o is LSL_Vector)
            {
                LSL_Vector v = (LSL_Vector)o;
                return JsonNode.String("<" + SixDecimals(v.X) + ", " + SixDecimals(v.Y) + ", " + SixDecimals(v.Z) + ">");
            }

            if (o is string)
            {
                string str = (string)o;
                if (str == ScriptBaseClass.JSON_NULL)
                    return JsonNode.Null();
                if (str == ScriptBaseClass.JSON_FALSE)
                    return JsonNode.Boolean(false);
                if (str == ScriptBaseClass.JSON_TRUE)
                    return JsonNode.Boolean(true);

                string trimmed = LslJson.Trim(str);
                if (IsJsonFramed(trimmed, '[', ']') || IsJsonFramed(trimmed, '{', '}'))
                {
                    // a bracketed string is JSON, embedded as it was given when that is strict JSON; text that is not JSON is JSON_INVALID
                    JsonNode embedded = LslJson.Parse(trimmed);
                    embedded.Verbatim = true;
                    return embedded;
                }

                if (IsJsonFramed(str, '"', '"'))
                {
                    try
                    {
                        return LslJson.Parse(str); // a quoted JSON string: its value, unescaped
                    }
                    catch (LslJsonException)
                    {
                        // not a valid JSON string: it is just text that happens to contain quotes
                    }
                }
                return LslJson.StringValue(str);
            }

            throw new Exception(ScriptBaseClass.JSON_INVALID);
        }

        private bool IsJsonFramed(string str, char start, char end)
        {
            return ((str.Length >= 2) && (str[0] == start) && (str[str.Length - 1] == end));
        }

        // A string specifier of digits only reads an array's elements by position, as Second Life does.
        private static bool TryArrayIndex(object spec, out int index)
        {
            index = 0;
            string text = spec as string;
            if (text == null || text.Length == 0 || text.Length > 9)
                return false;
            foreach (char c in text)
            {
                if (c < '0' || c > '9')
                    return false;
            }
            index = int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);
            return true;
        }

        private JsonNode JsonGetSpecific(JsonNode o, LSL_List specifiers, int i)
        {
            if (specifiers.Length == 0)
                return o;

            object spec = specifiers.Data[i];
            JsonNode nextVal = null;
            if (o.Kind == JsonKind.Array)
            {
                int index;
                if (spec is int)
                    index = (int)spec;
                else if (!TryArrayIndex(spec, out index))
                    index = -1;
                if (index >= 0 && index < o.Items.Count)
                    nextVal = o.Items[index];
            }
            else if (o.Kind == JsonKind.Object)
            {
                if (spec is string)
                    nextVal = o.Member((string)spec);
            }
            if (nextVal != null)
            {
                if (specifiers.Data.Length - 1 > i)
                    return JsonGetSpecific(nextVal, specifiers, i + 1);
            }
            return nextVal;
        }

        // Thrown to leave the document as it is: a specifier that is neither an integer nor a string (a float, a vector) names nothing.
        private sealed class JsonSetNoop : Exception
        {
        }

        /// <summary>
        /// Sets, appends or deletes a value in a document. A document the path does not fit is repaired, as Second Life does: a
        /// node of the wrong kind on the way (a key on an array, an index on an object, a scalar) is replaced by the container the
        /// path needs, and what it held is lost. Text that cannot be read as JSON at all is not repaired: it is JSON_INVALID, so a
        /// script's data is not thrown away for a typing mistake.
        /// </summary>
        public string llJsonSetValue(string str, LSL_List specifiers, string value)
        {
            str = StripBOM(str);
            JsonNode root = null;
            try
            {
                root = LslJson.Parse(str); // null for blank text
                if (root != null)
                    JsonOneMemberPerKey(root); // the document is rewritten, so a repeated key is written once: first place, last value
                bool delete = value == ScriptBaseClass.JSON_DELETE;

                if (specifiers.Length == 0)
                {
                    // the whole document is replaced by the value
                    return delete ? ScriptBaseClass.JSON_DELETE : LslJson.Serialize(JsonValueNode(value));
                }

                JsonNode valueNode = delete ? null : JsonValueNode(value);
                JsonNode result = JsonSet(root, specifiers, 0, valueNode);
                return LslJson.Serialize(result);
            }
            catch (JsonSetNoop)
            {
                if (root != null)
                    return LslJson.Serialize(root);
            }
            catch (Exception)
            {
            }
            return ScriptBaseClass.JSON_INVALID;
        }

        private static void JsonOneMemberPerKey(JsonNode node)
        {
            if (node.Kind == JsonKind.Array)
            {
                foreach (JsonNode item in node.Items)
                    JsonOneMemberPerKey(item);
            }
            else if (node.Kind == JsonKind.Object)
            {
                var place = new Dictionary<string, int>(StringComparer.Ordinal);
                var kept = new List<KeyValuePair<string, JsonNode>>(node.Members.Count);
                foreach (KeyValuePair<string, JsonNode> member in node.Members)
                {
                    JsonOneMemberPerKey(member.Value);
                    if (place.TryGetValue(member.Key, out int at))
                        kept[at] = member;
                    else
                    {
                        place[member.Key] = kept.Count;
                        kept.Add(member);
                    }
                }
                node.Members = kept;
            }
        }

        // The node a value text means: JSON when it is JSON (a number keeps the text it was written with), the constants, else a string.
        private JsonNode JsonValueNode(string val)
        {
            return DetectJson(val) ?? JsonNode.String(val);
        }

        // Applies specifiers[i..] to a node and returns the node that takes its place (the same one unless it had to be replaced).
        private JsonNode JsonSet(JsonNode node, LSL_List specifiers, int i, JsonNode value)
        {
            object spec = specifiers.Data[i];
            bool last = i == specifiers.Data.Length - 1;

            if (spec is int)
            {
                int v = (int)spec;
                if (node == null || node.Kind != JsonKind.Array)
                    node = JsonNode.NewArray(); // an index names an array: whatever was there is replaced

                if (v == ScriptBaseClass.JSON_APPEND || v == node.Items.Count)
                {
                    if (last && value == null)
                        throw new Exception(ScriptBaseClass.JSON_INVALID); // nothing to delete past the end
                    node.Items.Add(JsonBuild(specifiers, i + 1, value));
                }
                else if (v < 0 || v > node.Items.Count)
                {
                    throw new Exception(ScriptBaseClass.JSON_INVALID);
                }
                else if (last)
                {
                    if (value == null)
                        node.Items.RemoveAt(v);
                    else
                        node.Items[v] = value;
                }
                else
                {
                    node.Items[v] = JsonSet(node.Items[v], specifiers, i + 1, value);
                }
                return node;
            }

            if (spec is string)
            {
                string key = (string)spec;
                if (node == null || node.Kind != JsonKind.Object)
                    node = JsonNode.NewObject(); // a key names an object

                JsonNode existing = node.Member(key);
                if (existing == null)
                {
                    if (last && value == null)
                        throw new Exception(ScriptBaseClass.JSON_INVALID);
                    node.SetMember(key, JsonBuild(specifiers, i + 1, value));
                }
                else if (last)
                {
                    if (value == null)
                        node.RemoveMember(key);
                    else
                        node.SetMember(key, value);
                }
                else
                {
                    node.SetMember(key, JsonSet(existing, specifiers, i + 1, value));
                }
                return node;
            }

            throw new JsonSetNoop();
        }

        // The new nodes for the rest of a path below a node that did not exist.
        private JsonNode JsonBuild(LSL_List specifiers, int i, JsonNode value)
        {
            if (i >= specifiers.Data.Length)
            {
                if (value == null)
                    throw new Exception(ScriptBaseClass.JSON_INVALID); // JSON_DELETE of something that is not there
                return value;
            }

            object spec = specifiers.Data[i];
            if (spec is int)
            {
                int v = (int)spec;
                if (v != 0 && v != ScriptBaseClass.JSON_APPEND)
                    throw new Exception(ScriptBaseClass.JSON_INVALID); // an index past the end of an array that has no elements
                JsonNode array = JsonNode.NewArray();
                array.Items.Add(JsonBuild(specifiers, i + 1, value));
                return array;
            }
            if (spec is string)
            {
                JsonNode map = JsonNode.NewObject();
                map.Members.Add(new KeyValuePair<string, JsonNode>((string)spec, JsonBuild(specifiers, i + 1, value)));
                return map;
            }
            throw new JsonSetNoop();
        }

        public string llJsonValueType(string str, LSL_List specifiers)
        {
            str = StripBOM(str);
            JsonNode o = DetectJson(str);
            if (o == null)
                return ScriptBaseClass.JSON_INVALID;

            JsonNode specVal = JsonGetSpecific(o, specifiers, 0);
            if (specVal == null)
                return ScriptBaseClass.JSON_INVALID;

            switch (specVal.Kind)
            {
                case JsonKind.Array:
                    return ScriptBaseClass.JSON_ARRAY;
                case JsonKind.Boolean:
                    return specVal.Bool ? ScriptBaseClass.JSON_TRUE : ScriptBaseClass.JSON_FALSE;
                case JsonKind.Integer:
                case JsonKind.Real:
                    return ScriptBaseClass.JSON_NUMBER;
                case JsonKind.Object:
                    return ScriptBaseClass.JSON_OBJECT;
                case JsonKind.String:
                    return ScriptBaseClass.JSON_STRING;
                case JsonKind.Null:
                    return ScriptBaseClass.JSON_NULL;
            }

            return ScriptBaseClass.JSON_INVALID;
        }
    }
}
