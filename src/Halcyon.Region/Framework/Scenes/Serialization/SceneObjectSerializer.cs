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

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Xml;
using log4net;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Region.Framework.Scenes.Serialization
{
    /// <summary>
    /// Serialize and deserialize scene objects.
    /// </summary>
    /// This should really be in Halcyon.Framework.Serialization but this would mean circular dependency problems
    /// right now - hopefully this isn't forever.
    public class SceneObjectSerializer
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);
        
        /// <summary>
        /// Says, in one warning, that an object asset repeated a part's id and the later parts were dropped (<see cref="SceneObjectGroup.RepeatedPartsDropped"/>). The readers do not know the asset's
        /// id; the caller that does (a rez from a prim's contents, a save gathering assets, an archive load) calls this once for the asset it read. Nothing is said for an object that repeats nothing.
        /// </summary>
        internal static void WarnAboutRepeatedParts(UUID assetId, SceneObjectGroup read)
        {
            if (read != null && read.RepeatedPartsDropped > 0)
                m_log.WarnFormat("[SERIALIZER]: Object asset {0} repeats a part's id: the first part of each id is kept and {1} later {2} dropped.",
                    assetId, read.RepeatedPartsDropped, read.RepeatedPartsDropped == 1 ? "part was" : "parts were");
        }

        /// <summary>
        /// Deserialize a scene object from the original xml format
        /// </summary>
        /// <param name="serialization"></param>
        /// <returns></returns>
        public static SceneObjectGroup FromOriginalXmlFormat(string serialization)
        {
            return FromOriginalXmlFormat(UUID.Zero, serialization);
        }

        /// <summary>
        /// Deserialize a scene object from the original xml format
        /// </summary>
        /// <param name="serialization"></param>
        /// <returns></returns>
        public static SceneObjectGroup FromOriginalXmlFormat(UUID fromUserInventoryItemID, string xmlData)
        {
            //m_log.DebugFormat("[SOG]: Starting deserialization of SOG");
            //int time = System.Environment.TickCount;

            SceneObjectGroup sceneObject = new SceneObjectGroup();            

            // libomv.types changes UUID to Guid
            xmlData = xmlData.Replace("<UUID>", "<Guid>");
            xmlData = xmlData.Replace("</UUID>", "</Guid>");

            // Handle Nested <UUID><UUID> property
            xmlData = xmlData.Replace("<Guid><Guid>", "<UUID><Guid>");
            xmlData = xmlData.Replace("</Guid></Guid>", "</Guid></UUID>");

            try
            {
                StringReader  sr;
                XmlTextReader reader;
                XmlNodeList   parts;
                XmlDocument   doc;
                int           linkNum;

                doc = new XmlDocument();
                doc.LoadXml(xmlData);
                parts = doc.GetElementsByTagName("RootPart");

                if (parts.Count == 0)
                {
                    throw new Exception("Invalid Xml format - no root part");
                }
                else
                {
                    sr = new StringReader(parts[0].InnerXml);
                    reader = new XmlTextReader(sr);
                    sceneObject.SetRootPart(SceneObjectPart.FromXml(fromUserInventoryItemID, reader));
                    reader.Close();
                    sr.Close();
                }

                parts = doc.GetElementsByTagName("Part");

                for (int i = 0; i < parts.Count; i++)
                {
                    sr = new StringReader(parts[i].InnerXml);
                    reader = new XmlTextReader(sr);
                    SceneObjectPart part = SceneObjectPart.FromXml(reader);
                    linkNum = part.LinkNum;
                    // an object asset may repeat a part's id: the first part of an id is kept
                    if (sceneObject.AddPartKeepingFirst(part))
                    {
                        part.LinkNum = linkNum;
                        part.TrimPermissions();
                        part.StoreUndoState();
                    }
                    reader.Close();
                    sr.Close();
                }

                // Script state may, or may not, exist. Not having any, is NOT
                // ever a problem.
                sceneObject.LoadScriptState(doc);
                ReadLinksetData(doc, sceneObject);
                ReadRezOrigin(doc, sceneObject);

                //m_log.DebugFormat("[SERIALIZER]: Finished deserialization of SOG {0}, {1}ms", Name, System.Environment.TickCount - time);
                return sceneObject;
            }
            catch (Exception e)
            {
                m_log.ErrorFormat(
                    "[SERIALIZER]: Deserialization of xml1 failed with {0}.", e);
            }
            return null;
        }      

        /// <summary>
        /// Serialize a scene object to the original xml format
        /// </summary>
        /// <param name="sceneObject"></param>
        /// <returns></returns>        
        public static string ToOriginalXmlFormat(SceneObjectGroup sceneObject, StopScriptReason stopScriptReason)
        {
            using (StringWriter sw = new StringWriter())
            {
                using (XmlTextWriter writer = new XmlTextWriter(sw))
                {
                    ToOriginalXmlFormat(sceneObject, writer, stopScriptReason);
                }

                return sw.ToString();
            }
        }

        /// <summary>
        /// Serialize a scene object to the 'xml2' format.
        /// </summary>
        /// <param name="sceneObject"></param>
        /// <returns></returns>               
        public static string ToOriginalXmlFormat(SceneObjectGroup sceneObject, bool stopScripts)
        {
            StopScriptReason reason = stopScripts ? StopScriptReason.Derez : StopScriptReason.None;
            return ToOriginalXmlFormat(sceneObject, reason);
        }

        /// <summary>
        /// Serialize a scene object to the original xml format
        /// </summary>
        /// <param name="sceneObject"></param>
        /// <returns></returns>            
        public static void ToOriginalXmlFormat(SceneObjectGroup sceneObject, XmlTextWriter writer, StopScriptReason stopScriptReason)
        {
            //m_log.DebugFormat("[SERIALIZER]: Starting serialization of {0}", Name);
            //int time = System.Environment.TickCount;

            writer.WriteStartElement(String.Empty, "SceneObjectGroup", String.Empty);
            writer.WriteStartElement(String.Empty, "RootPart", String.Empty);
            sceneObject.RootPart.ToXml(writer);
            writer.WriteEndElement();
            writer.WriteStartElement(String.Empty, "OtherParts", String.Empty);

            foreach (SceneObjectPart part in sceneObject.GetParts())
            {
                if (part.UUID != sceneObject.RootPart.UUID)
                {
                    writer.WriteStartElement(String.Empty, "Part", String.Empty);
                    part.ToXml(writer);
                    writer.WriteEndElement();
                }
            }

            writer.WriteEndElement(); // OtherParts
            WriteLinksetData(writer, sceneObject);
            WriteRezOrigin(writer, sceneObject);
            // sceneObject.SaveScriptedState(writer, stopScriptReason);
            writer.WriteEndElement(); // SceneObjectGroup

            //m_log.DebugFormat("[SERIALIZER]: Finished serialization of SOG {0}, {1}ms", Name, System.Environment.TickCount - time);
        }
        
        /// <summary>The group-level element that holds a linkset's key-value store (handoff brief 105 batch S2-1, ADR scripting/0003): Halcyon's own name, so that it cannot collide with another server's element for the same feature.</summary>
        internal const string LinksetDataElement = "HalcyonLinksetData";

        /// <summary>Base64 of the longest legal store, and a little room for whitespace: a longer text is refused before it is decoded.</summary>
        private const int MaxLinksetDataText = (LinksetData.MaxEncodedBytes + 2) / 3 * 4 + 64;

        /// <summary>Writes the store as the base64 of its encoded bytes, only when it is not empty, so an object without one is the XML it was before.</summary>
        private static void WriteLinksetData(XmlTextWriter writer, SceneObjectGroup sceneObject)
        {
            byte[] bytes = sceneObject.LinksetData.ToBytes();
            if (bytes != null)
                writer.WriteElementString(LinksetDataElement, Convert.ToBase64String(bytes));
        }

        /// <summary>
        /// Reads the store from the element that is a direct child of the group (never one tucked inside a part). A text that is not base64, or bytes that fail a check of the layout, drop the
        /// store only; the log line says which object and which check, never a name, a value or a pass phrase.
        /// </summary>
        private static void ReadLinksetData(XmlDocument doc, SceneObjectGroup sceneObject)
        {
            XmlElement root = doc.DocumentElement;
            if (root == null)
                return;

            foreach (XmlNode node in root.ChildNodes)
            {
                if (node.NodeType != XmlNodeType.Element || node.Name != LinksetDataElement)
                    continue;

                string text = node.InnerText;
                byte[] bytes = null;
                if (text.Length > MaxLinksetDataText)
                {
                    m_log.WarnFormat("[LINKSET DATA]: dropped the stored linkset data of object {0} read from object XML: {1}", sceneObject.UUID, LinksetStoreError.TooLong);
                    return;
                }

                try
                {
                    bytes = Convert.FromBase64String(text);
                }
                catch (FormatException)
                {
                    m_log.WarnFormat("[LINKSET DATA]: dropped the stored linkset data of object {0} read from object XML: not base64", sceneObject.UUID);
                    return;
                }

                sceneObject.LoadLinksetData(bytes, "object XML");
                return;
            }
        }

        /// <summary>The group-level elements that hold how a group was rezzed (handoff brief 105 batch S1-4): Halcyon's own names. The key is a UUID in text; the start string is the base64 of its UTF-8 bytes, so that no character can break the XML.</summary>
        internal const string RezzerKeyElement = "HalcyonRezzerKey";
        internal const string StartStringElement = "HalcyonStartString";

        /// <summary>Base64 of the longest legal start string, and a little room for whitespace: a longer text is refused before it is decoded.</summary>
        private const int MaxStartStringText = (SceneObjectGroup.MaxStartStringBytes + 2) / 3 * 4 + 16;

        /// <summary>Writes each element only when it has a value, so an object that was not rezzed with them is the XML it was before.</summary>
        private static void WriteRezOrigin(XmlTextWriter writer, SceneObjectGroup sceneObject)
        {
            if (sceneObject.RezzerId != UUID.Zero)
                writer.WriteElementString(RezzerKeyElement, sceneObject.RezzerId.ToString());
            if (sceneObject.StartString.Length > 0)
                writer.WriteElementString(StartStringElement, Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(sceneObject.StartString)));
        }

        /// <summary>
        /// Reads the two elements from direct children of the group (never ones tucked inside a part or a task inventory item), the first of each kind. A bad value drops that value only; the log line says
        /// which object and what failed, never a key or a text.
        /// </summary>
        private static void ReadRezOrigin(XmlDocument doc, SceneObjectGroup sceneObject)
        {
            XmlElement root = doc.DocumentElement;
            if (root == null)
                return;

            bool sawKey = false, sawString = false;
            foreach (XmlNode node in root.ChildNodes)
            {
                if (node.NodeType != XmlNodeType.Element)
                    continue;

                if (node.Name == RezzerKeyElement && !sawKey)
                {
                    sawKey = true;
                    if (UUID.TryParse(node.InnerText.Trim(), out UUID rezzer))
                        sceneObject.LoadRezzerId(rezzer);
                    else
                        m_log.WarnFormat("[REZ ORIGIN]: dropped the stored rezzer of object {0} read from object XML: not a key", sceneObject.UUID);
                }
                else if (node.Name == StartStringElement && !sawString)
                {
                    sawString = true;
                    string text = node.InnerText;
                    if (text.Length > MaxStartStringText)
                    {
                        m_log.WarnFormat("[REZ ORIGIN]: dropped the stored start string of object {0} read from object XML: longer than {1} bytes", sceneObject.UUID, SceneObjectGroup.MaxStartStringBytes);
                        continue;
                    }

                    try
                    {
                        sceneObject.LoadStartString(Convert.FromBase64String(text), "object XML");
                    }
                    catch (FormatException)
                    {
                        m_log.WarnFormat("[REZ ORIGIN]: dropped the stored start string of object {0} read from object XML: not base64", sceneObject.UUID);
                    }
                }
            }
        }

        public static SceneObjectGroup FromXml2Format(string xmlData)
        {
            //m_log.DebugFormat("[SOG]: Starting deserialization of SOG");
            //int time = System.Environment.TickCount;

            SceneObjectGroup sceneObject = new SceneObjectGroup();
            
            // libomv.types changes UUID to Guid
            xmlData = xmlData.Replace("<UUID>", "<Guid>");
            xmlData = xmlData.Replace("</UUID>", "</Guid>");

            // Handle Nested <UUID><UUID> property
            xmlData = xmlData.Replace("<Guid><Guid>", "<UUID><Guid>");
            xmlData = xmlData.Replace("</Guid></Guid>", "</Guid></UUID>");

            try
            {
                XmlDocument doc = new XmlDocument();
                doc.LoadXml(xmlData);

                XmlNodeList parts = doc.GetElementsByTagName("SceneObjectPart");

                // Process the root part first
                if (parts.Count > 0)
                {
                    StringReader      sr = new StringReader(parts[0].OuterXml);
                    XmlTextReader reader = new XmlTextReader(sr);
                    sceneObject.SetRootPart(SceneObjectPart.FromXml(reader));
                    reader.Close();
                    sr.Close();
                }

                // Then deal with the rest
                for (int i = 1; i < parts.Count; i++)
                {
                    StringReader      sr = new StringReader(parts[i].OuterXml);
                    XmlTextReader reader = new XmlTextReader(sr);
                    SceneObjectPart part = SceneObjectPart.FromXml(reader);

                    int originalLinkNum = part.LinkNum;
                    // an object asset may repeat a part's id: the first part of an id is kept
                    if (sceneObject.AddPartKeepingFirst(part))
                    {
                        // SceneObjectGroup.AddPart() tries to be smart and automatically set the LinkNum.
                        // We override that here
                        if (originalLinkNum != 0)
                            part.LinkNum = originalLinkNum;

                        part.StoreUndoState();
                    }
                    reader.Close();
                    sr.Close();
                }

                // Script state may, or may not, exist. Not having any, is NOT
                // ever a problem.

                sceneObject.LoadScriptState(doc);
                ReadLinksetData(doc, sceneObject);
                ReadRezOrigin(doc, sceneObject);
                //m_log.DebugFormat("[SERIALIZER]: Finished deserialization of SOG {0}, {1}ms", Name, System.Environment.TickCount - time);
                return sceneObject;
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[SERIALIZER]: Deserialization of xml2 failed with {0}.", e);
            }
            return null;
        }         

        /// <summary>
        /// Serialize a scene object to the 'xml2' format.
        /// </summary>
        /// <param name="sceneObject"></param>
        /// <returns></returns>               
        public static string ToXml2Format(SceneObjectGroup sceneObject, bool stopScripts)
        {
            StopScriptReason reason = stopScripts ? StopScriptReason.Derez : StopScriptReason.None;
            return ToXml2Format(sceneObject, reason, true);
        }

        public static string ToXml2Format(SceneObjectGroup sceneObject, StopScriptReason stopScriptReason, bool saveScriptState)
        {
            using (StringWriter sw = new StringWriter())
            {
                using (XmlTextWriter writer = new XmlTextWriter(sw))
                {
                    ToXml2Format(sceneObject, writer, stopScriptReason);
                }

                return sw.ToString();
            }
        }

        public static void ToXml2Format(SceneObjectGroup sceneObject, XmlTextWriter writer, StopScriptReason stopScriptReason)
        {
            ToXml2Format(sceneObject, writer, stopScriptReason, true);
        }

        /// <summary>
        /// Serialize a scene object to the 'xml2' format.
        /// </summary>
        /// <param name="sceneObject"></param>
        /// <returns></returns>          
        public static void ToXml2Format(SceneObjectGroup sceneObject, XmlTextWriter writer, StopScriptReason stopScriptReason, bool saveScriptState)
        {
            //m_log.DebugFormat("[SERIALIZER]: Starting serialization of SOG {0} to XML2", Name);
            //int time = System.Environment.TickCount;

            writer.WriteStartElement(String.Empty, "SceneObjectGroup", String.Empty);
            sceneObject.RootPart.ToXml(writer);
            writer.WriteStartElement(String.Empty, "OtherParts", String.Empty);
            
            foreach (SceneObjectPart part in sceneObject.GetParts())
            {
                if (part.UUID != sceneObject.RootPart.UUID)
                {
                    part.ToXml(writer);
                }
            }

            writer.WriteEndElement(); // End of OtherParts
            WriteLinksetData(writer, sceneObject);
            WriteRezOrigin(writer, sceneObject);
            if (saveScriptState)
            {
                sceneObject.SaveScriptedState(writer, stopScriptReason);
            }
            writer.WriteEndElement(); // End of SceneObjectGroup

            //m_log.DebugFormat("[SERIALIZER]: Finished serialization of SOG {0} to XML2, {1}ms", Name, System.Environment.TickCount - time);
        }   
    }
}
