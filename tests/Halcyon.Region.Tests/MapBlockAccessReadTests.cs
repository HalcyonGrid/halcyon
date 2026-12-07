using System.Collections;
using System.Collections.Generic;
using Halcyon.Framework;
using Halcyon.Region.Communications.OGS1;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The <c>access</c> (maturity rating) of a <c>map_block</c> answer, read by a region of any release from a grid server of any release (rolling upgrades, ADR 0047). A grid server of 10.0.0 and 10.0.1
    /// sent it as a byte, which the XML-RPC writer emits as an empty value: a region reads that as 0 and never throws. A grid server of 10.0.2 and later sends an integer, which is read as it is.
    /// </summary>
    [TestFixture]
    public class MapBlockAccessReadTests
    {
        private static List<MapBlockData> ReadAnswerSentWith(object access)
        {
            Hashtable block = new Hashtable
            {
                ["x"] = "1001", ["y"] = "1000", ["name"] = "Next", ["access"] = access, ["region-flags"] = 512, ["water-height"] = 0, ["agents"] = 1,
                ["map-image-id"] = LibreMetaverse.UUID.Zero.ToString(),
            };
            Hashtable answer = new Hashtable { ["sim-profiles"] = new ArrayList { block } };

            // over the wire, as a region receives it
            Hashtable received = (Hashtable)XmlRpcWire.DeserializeResponse(XmlRpcWire.Serialize(new XmlRpcResponse { Value = answer })).Value;
            return OGS1GridServices.ReadMapBlocks(received);
        }

        [TestCase(13)]
        [TestCase(21)]
        [TestCase(42)]
        public void AnIntegerAccessFromAFixedGridServerIsRead(int access)
        {
            Assert.That(ReadAnswerSentWith(access)[0].Access, Is.EqualTo((byte)access));
        }

        [Test]
        public void TheEmptyAccessOfAnOldGridServerIsReadAsZeroWithoutAnException()
        {
            List<MapBlockData> blocks = null;
            Assert.DoesNotThrow(() => blocks = ReadAnswerSentWith((byte)13));

            Assert.That(blocks, Has.Count.EqualTo(1));
            Assert.That(blocks[0].Access, Is.EqualTo((byte)0), "what the region always read from that answer");
            Assert.That(blocks[0].Name, Is.EqualTo("Next"));
        }
    }
}
