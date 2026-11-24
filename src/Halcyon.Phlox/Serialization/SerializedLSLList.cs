using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

using ProtoBuf;

namespace Halcyon.Phlox.Serialization
{
    /// <summary>
    /// This class is a representation of the LSLList primitive type but can be serialized
    /// </summary>
    [ProtoContract]
    public class SerializedLSLList
    {
        [ProtoMember(1)]
        public List<SerializedLSLPrimitive> ListContents;

        /// <summary>
        /// The positions of the entries that are keys (<see cref="Types.LSLList.IsKey"/>), ascending. An optional, additive field (compiler-output version 2): a list with no key entry does not write it,
        /// a state written before it reads as a list with none, and a build that does not know it ignores it and reads the keys as strings.
        /// </summary>
        [ProtoMember(2)]
        public List<int> KeyPositions;

        /// <summary>
        /// Create a new Serializable List from the LSLList primitive type 
        /// </summary>
        /// <param name="lSLList"></param>
        /// <returns></returns>
        public static SerializedLSLList FromList(Types.LSLList lSLList)
        {
            SerializedLSLList list = new SerializedLSLList();
            list.ListContents = new List<SerializedLSLPrimitive>();

            foreach (object obj in lSLList.Members)
            {
                SerializedLSLPrimitive primitive = new SerializedLSLPrimitive();
                primitive.Value = obj;
                list.ListContents.Add(primitive);
            }

            if (lSLList.HasKeys)
            {
                for (int i = 0; i < lSLList.Length; i++)
                {
                    if (lSLList.IsKey(i))
                    {
                        if (list.KeyPositions == null)
                        {
                            list.KeyPositions = new List<int>();
                        }
                        list.KeyPositions.Add(i);
                    }
                }
            }

            return list;
        }


        public SerializedLSLList()
        {
        }

        /// <summary>
        /// Transforms this list into an LSLList primitive type
        /// </summary>
        /// <returns></returns>
        public Types.LSLList ToList()
        {
            object[] members;

            if (ListContents != null)
            {
                members = new object[ListContents.Count];
            }
            else
            {
                members = new object[0];
            }

            for (int i = 0; i < members.Length; i++)
            {
                members[i] = ListContents[i].Value;
            }

            bool[] keys = null;
            if (KeyPositions != null)
            {
                keys = new bool[members.Length];
                foreach (int position in KeyPositions)
                {
                    // A position outside the list (a damaged state) is ignored.
                    if (position >= 0 && position < keys.Length)
                    {
                        keys[position] = true;
                    }
                }
            }

            Types.LSLList lslList = new Types.LSLList(members, keys);
            return lslList;
        }
    }
}
