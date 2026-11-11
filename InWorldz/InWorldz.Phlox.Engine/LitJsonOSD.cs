/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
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

using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using LitJson;

namespace InWorldz.Phlox.Engine
{
    /// <summary>
    /// Converts between LitJson documents and OSD trees for the LSL JSON functions.
    /// </summary>
    /// <remarks>
    /// LibreMetaverse 1.x did this itself, with LitJson inside. LibreMetaverse 3 parses and
    /// writes JSON with a different engine, whose handling of numbers, empty strings and
    /// default values differs in ways scripts can observe. llJsonGetValue, llJson2List,
    /// llList2Json and friends are a compatibility contract with existing scripts, so the
    /// 1.x conversion is kept here verbatim.
    /// </remarks>
    internal static class LitJsonOSD
    {
        public static OSD DeserializeJson(string json)
        {
            return DeserializeJson(JsonMapper.ToObject(json));
        }

        public static OSD DeserializeJson(JsonData json)
        {
            if (json == null)
            {
                return new OSD();
            }
            switch (json.GetJsonType())
            {
            case JsonType.Boolean:
                return OSD.FromBoolean((bool)json);
            case JsonType.Int:
                return OSD.FromInteger((int)json);
            case JsonType.Long:
                return OSD.FromLong((long)json);
            case JsonType.Double:
                return OSD.FromReal((double)json);
            case JsonType.String:
            {
                string value = (string)json;
                if (!string.IsNullOrEmpty(value))
                {
                    return OSD.FromString(value);
                }
                return new OSD();
            }
            case JsonType.Array:
            {
                OSDArray oSDArray = new OSDArray(json.Count);
                for (int i = 0; i < json.Count; i++)
                {
                    oSDArray.Add(DeserializeJson(json[i]));
                }
                return oSDArray;
            }
            case JsonType.Object:
            {
                OSDMap oSDMap = new OSDMap(json.Count);
                IDictionaryEnumerator enumerator = ((IOrderedDictionary)json).GetEnumerator();
                while (enumerator.MoveNext())
                {
                    oSDMap.Add((string)enumerator.Key, DeserializeJson((JsonData)enumerator.Value));
                }
                return oSDMap;
            }
            default:
                return new OSD();
            }
        }

        public static string SerializeJsonString(OSD osd)
        {
            return SerializeJson(osd, false).ToJson();
        }

        public static JsonData SerializeJson(OSD osd, bool preserveDefaults)
        {
            switch (osd.Type)
            {
            case OSDType.Boolean:
                return new JsonData(osd.AsBoolean());
            case OSDType.Integer:
                return new JsonData(osd.AsInteger());
            case OSDType.Real:
                return new JsonData(osd.AsReal());
            case OSDType.String:
            case OSDType.UUID:
            case OSDType.Date:
            case OSDType.URI:
                return new JsonData(osd.AsString());
            case OSDType.Binary:
            {
                byte[] array = osd.AsBinary();
                JsonData jsonData4 = new JsonData();
                jsonData4.SetJsonType(JsonType.Array);
                byte[] array2 = array;
                foreach (byte number in array2)
                {
                    jsonData4.Add(new JsonData(number));
                }
                return jsonData4;
            }
            case OSDType.Array:
            {
                JsonData jsonData3 = new JsonData();
                jsonData3.SetJsonType(JsonType.Array);
                {
                    foreach (OSD item in (IEnumerable<OSD>)(OSDArray)osd)
                    {
                        jsonData3.Add(SerializeJson(item, preserveDefaults));
                    }
                    return jsonData3;
                }
            }
            case OSDType.Map:
            {
                JsonData jsonData = new JsonData();
                jsonData.SetJsonType(JsonType.Object);
                {
                    foreach (KeyValuePair<string, OSD> item2 in (OSDMap)osd)
                    {
                        JsonData jsonData2 = (preserveDefaults ? SerializeJson(item2.Value, preserveDefaults) : SerializeJsonNoDefaults(item2.Value));
                        if (jsonData2 != null)
                        {
                            jsonData[item2.Key] = jsonData2;
                        }
                    }
                    return jsonData;
                }
            }
            default:
                return new JsonData(null);
            }
        }

        private static JsonData SerializeJsonNoDefaults(OSD osd)
        {
            switch (osd.Type)
            {
            case OSDType.Boolean:
            {
                bool flag = osd.AsBoolean();
                if (flag)
                {
                    return new JsonData(flag);
                }
                return null;
            }
            case OSDType.Integer:
            {
                int num2 = osd.AsInteger();
                if (num2 != 0)
                {
                    return new JsonData(num2);
                }
                return null;
            }
            case OSDType.Real:
            {
                double num = osd.AsReal();
                if (num != 0.0)
                {
                    return new JsonData(num);
                }
                return null;
            }
            case OSDType.String:
            case OSDType.Date:
            case OSDType.URI:
            {
                string text = osd.AsString();
                if (!string.IsNullOrEmpty(text))
                {
                    return new JsonData(text);
                }
                return null;
            }
            case OSDType.UUID:
            {
                UUID uUID = osd.AsUUID();
                if (!(uUID == UUID.Zero))
                {
                    return new JsonData(uUID.ToString());
                }
                return null;
            }
            case OSDType.Binary:
            {
                byte[] array = osd.AsBinary();
                if (array == Utils.EmptyBytes)
                {
                    return null;
                }
                JsonData jsonData4 = new JsonData();
                jsonData4.SetJsonType(JsonType.Array);
                byte[] array2 = array;
                foreach (byte number in array2)
                {
                    jsonData4.Add(new JsonData(number));
                }
                return jsonData4;
            }
            case OSDType.Array:
            {
                JsonData jsonData3 = new JsonData();
                jsonData3.SetJsonType(JsonType.Array);
                {
                    foreach (OSD item in (IEnumerable<OSD>)(OSDArray)osd)
                    {
                        jsonData3.Add(SerializeJson(item, preserveDefaults: false));
                    }
                    return jsonData3;
                }
            }
            case OSDType.Map:
            {
                JsonData jsonData = new JsonData();
                jsonData.SetJsonType(JsonType.Object);
                {
                    foreach (KeyValuePair<string, OSD> item2 in (OSDMap)osd)
                    {
                        JsonData jsonData2 = SerializeJsonNoDefaults(item2.Value);
                        if (jsonData2 != null)
                        {
                            jsonData[item2.Key] = jsonData2;
                        }
                    }
                    return jsonData;
                }
            }
            default:
                return null;
            }
        }
    }
}
