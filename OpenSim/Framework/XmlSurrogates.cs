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

using LibreMetaverse;

namespace Halcyon.Framework
{
    // LibreMetaverse 3 made Vector3 and Quaternion read-only structs. XmlSerializer only
    // handles public writable members, so it writes such a value as an empty element and
    // reads it back as all zeroes, without any error. Every XML-serialized member of those
    // types is therefore marked [XmlIgnore] and paired with a property of one of the types
    // below, carrying the original element name:
    //
    //     [XmlIgnore]
    //     public Vector3 Scale { get; set; }
    //
    //     [XmlElement("Scale")]
    //     public XmlVector3 XmlScale { get { return Scale; } set { Scale = value; } }
    //
    // The XML produced is identical to what LibreMetaverse 1.x produced, which matters:
    // object assets, OAR files and offline messages in existing grids are stored in it.
    // XmlSerializationGuardTests fails if a member is added without this treatment.

    /// <summary>XML serialization stand-in for <see cref="Vector3"/>.</summary>
    public struct XmlVector3
    {
        public float X;
        public float Y;
        public float Z;

        public static implicit operator XmlVector3(Vector3 v)
        {
            return new XmlVector3 { X = v.X, Y = v.Y, Z = v.Z };
        }

        public static implicit operator Vector3(XmlVector3 v)
        {
            return new Vector3(v.X, v.Y, v.Z);
        }

        public static XmlVector3[] FromArray(Vector3[] source)
        {
            if (source == null)
                return null;

            XmlVector3[] result = new XmlVector3[source.Length];
            for (int i = 0; i < source.Length; i++)
                result[i] = source[i];
            return result;
        }

        public static Vector3[] ToArray(XmlVector3[] source)
        {
            if (source == null)
                return null;

            Vector3[] result = new Vector3[source.Length];
            for (int i = 0; i < source.Length; i++)
                result[i] = source[i];
            return result;
        }
    }

    /// <summary>XML serialization stand-in for <see cref="Quaternion"/>.</summary>
    public struct XmlQuaternion
    {
        public float X;
        public float Y;
        public float Z;
        public float W;

        public static implicit operator XmlQuaternion(Quaternion q)
        {
            return new XmlQuaternion { X = q.X, Y = q.Y, Z = q.Z, W = q.W };
        }

        public static implicit operator Quaternion(XmlQuaternion q)
        {
            return new Quaternion(q.X, q.Y, q.Z, q.W);
        }

        public static XmlQuaternion[] FromArray(Quaternion[] source)
        {
            if (source == null)
                return null;

            XmlQuaternion[] result = new XmlQuaternion[source.Length];
            for (int i = 0; i < source.Length; i++)
                result[i] = source[i];
            return result;
        }

        public static Quaternion[] ToArray(XmlQuaternion[] source)
        {
            if (source == null)
                return null;

            Quaternion[] result = new Quaternion[source.Length];
            for (int i = 0; i < source.Length; i++)
                result[i] = source[i];
            return result;
        }
    }
}
