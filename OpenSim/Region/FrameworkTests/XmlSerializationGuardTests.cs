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
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Xml.Serialization;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;

namespace OpenSim.Region.FrameworkTests
{
    /// <summary>
    /// LibreMetaverse 3 made Vector3, Quaternion and Color4 read-only. XmlSerializer writes a
    /// member of such a type as an empty element and reads it back as zeroes, silently. These
    /// tests keep that from reaching stored objects, parcels and messages. See XmlSurrogates.cs.
    /// </summary>
    [TestFixture]
    public class XmlSerializationGuardTests
    {
        /// <summary>
        /// Every type handed to an XmlSerializer somewhere in the code base. Add to this list
        /// when adding a new XML-serialized type.
        /// </summary>
        private static readonly Type[] XmlRoots =
        {
            typeof(SceneObjectPart),
            typeof(PrimitiveBaseShape),
            typeof(LandData),
            typeof(GridInstantMessage),
            typeof(TaskInventoryItem),
            typeof(ItemPermissionBlock),
            typeof(InventoryItemBase),
            typeof(InventoryFolderBase),
        };

        private static readonly HashSet<Type> Unserializable = new HashSet<Type> { typeof(Vector3), typeof(Quaternion), typeof(Color4) };

        [Test]
        public void NoXmlSerializedMemberUsesAReadOnlyStructDirectly()
        {
            List<string> offenders = new List<string>();
            HashSet<Type> seen = new HashSet<Type>();

            foreach (Type root in XmlRoots)
                Walk(root, seen, offenders);

            Assert.IsEmpty(offenders,
                "These members would be silently written as empty XML elements. Mark each [XmlIgnore] and pair it " +
                "with an XmlVector3/XmlQuaternion property as described in XmlSurrogates.cs:\n" + String.Join("\n", offenders));
        }

        private static void Walk(Type type, HashSet<Type> seen, List<string> offenders)
        {
            if (type == null)
                return;

            if (type.IsArray)
            {
                Walk(type.GetElementType(), seen, offenders);
                return;
            }

            if (type.IsGenericType)
            {
                foreach (Type argument in type.GetGenericArguments())
                    Walk(argument, seen, offenders);
            }

            if (!seen.Add(type) || type.IsPrimitive || type.IsEnum || type == typeof(string) || type.Namespace == null)
                return;

            // Framework and LibreMetaverse types either serialize correctly or are in the offender set.
            if (type.Namespace.StartsWith("System") || type.Namespace.StartsWith("LibreMetaverse"))
                return;

            if (typeof(IXmlSerializable).IsAssignableFrom(type))
                return;

            const BindingFlags PublicInstance = BindingFlags.Public | BindingFlags.Instance;

            foreach (FieldInfo field in type.GetFields(PublicInstance))
            {
                if (field.IsInitOnly || field.IsLiteral || field.GetCustomAttribute<XmlIgnoreAttribute>() != null)
                    continue;

                Check(type, field.Name, field.FieldType, seen, offenders);
            }

            foreach (PropertyInfo property in type.GetProperties(PublicInstance))
            {
                if (property.GetIndexParameters().Length > 0 || property.GetCustomAttribute<XmlIgnoreAttribute>() != null)
                    continue;

                bool readWrite = property.GetGetMethod() != null && property.GetSetMethod() != null;
                bool collection = property.GetGetMethod() != null && property.PropertyType != typeof(string)
                    && typeof(IEnumerable).IsAssignableFrom(property.PropertyType);

                if (readWrite || collection)
                    Check(type, property.Name, property.PropertyType, seen, offenders);
            }
        }

        private static void Check(Type owner, string name, Type memberType, HashSet<Type> seen, List<string> offenders)
        {
            Type core = memberType.IsArray ? memberType.GetElementType() : memberType;
            if (core.IsGenericType && core.GetGenericArguments().Length == 1)
                core = Unserializable.Contains(core.GetGenericArguments()[0]) ? core.GetGenericArguments()[0] : core;

            if (Unserializable.Contains(core))
                offenders.Add(owner.FullName + "." + name + " (" + memberType.Name + ")");
            else
                Walk(memberType, seen, offenders);
        }

        [Test]
        public void GridInstantMessagePositionSurvivesXml()
        {
            GridInstantMessage message = new GridInstantMessage();
            message.Position = new Vector3(1.5f, 2.5f, 3.5f);
            message.message = "hello";

            GridInstantMessage copy = RoundTrip(message);

            Assert.AreEqual(message.Position, copy.Position);
            Assert.AreEqual("hello", copy.message);
        }

        [Test]
        public void LandDataLandingPointSurvivesXml()
        {
            LandData land = new LandData();
            land.UserLocation = new Vector3(10f, 20f, 30f);
            land.UserLookAt = new Vector3(0f, 1f, 0f);

            LandData copy = RoundTrip(land);

            Assert.AreEqual(land.UserLocation, copy.UserLocation);
            Assert.AreEqual(land.UserLookAt, copy.UserLookAt);
        }

        [Test]
        public void KeyframeAnimationArraysSurviveXmlWithLegacyItemNames()
        {
            KeyframeAnimation animation = new KeyframeAnimation();
            animation.InitialPosition = new Vector3(1f, 2f, 3f);
            animation.InitialRotation = new Quaternion(0f, 0f, 0.7071068f, 0.7071068f);
            animation.PositionList = new[] { new Vector3(4f, 5f, 6f), new Vector3(7f, 8f, 9f) };
            animation.RotationList = new[] { Quaternion.Identity };

            string xml = ToXml(animation);

            // Array items must keep the element names LibreMetaverse 1.x produced.
            StringAssert.Contains("<Vector3>", xml);
            StringAssert.Contains("<Quaternion>", xml);

            KeyframeAnimation copy = FromXml<KeyframeAnimation>(xml);

            Assert.AreEqual(animation.InitialPosition, copy.InitialPosition);
            Assert.AreEqual(animation.InitialRotation, copy.InitialRotation);
            CollectionAssert.AreEqual(animation.PositionList, copy.PositionList);
            CollectionAssert.AreEqual(animation.RotationList, copy.RotationList);
        }

        [Test]
        public void VectorXmlMatchesTheFormatAlreadyInStorage()
        {
            // Written by a pre-.NET 11 Halcyon. Stored objects and messages look like this.
            const string stored =
                "<GridInstantMessage><Position><X>1</X><Y>2</Y><Z>3</Z></Position><message>stored</message></GridInstantMessage>";

            GridInstantMessage message = FromXml<GridInstantMessage>(stored);

            Assert.AreEqual(new Vector3(1f, 2f, 3f), message.Position);

            string rewritten = ToXml(message);
            StringAssert.Contains("<Position>", rewritten);
            StringAssert.Contains("<X>1</X>", rewritten);
            StringAssert.Contains("<Y>2</Y>", rewritten);
            StringAssert.Contains("<Z>3</Z>", rewritten);
            StringAssert.DoesNotContain("XmlPosition", rewritten);
        }

        private static T RoundTrip<T>(T value)
        {
            return FromXml<T>(ToXml(value));
        }

        private static string ToXml<T>(T value)
        {
            StringWriter writer = new StringWriter();
            new XmlSerializer(typeof(T)).Serialize(writer, value);
            return writer.ToString();
        }

        private static T FromXml<T>(string xml)
        {
            return (T)new XmlSerializer(typeof(T)).Deserialize(new StringReader(xml));
        }
    }
}
