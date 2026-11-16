using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ProtoBuf;

namespace Halcyon.Phlox.Types
{
    /// <summary>
    /// Represents a sentinal value that can be used for testing
    /// </summary>
    [ProtoContract]
    public class Sentinel
    {
        public readonly static Sentinel Instance = new Sentinel();

        // The sentinel is the initializer: a stream without the field must read back as 0xbadf00d.
#pragma warning disable PBN0020
        [ProtoMember(1, IsRequired = false)]
        public int SentinalValue = 0xbadf00d;
#pragma warning restore PBN0020
    }
}
