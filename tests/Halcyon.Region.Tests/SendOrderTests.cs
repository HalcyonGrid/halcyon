using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Region.CoreModules.Agent.SceneView;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The order a region sends a viewer its objects in: attachments and groups with sitting avatars, then groups in front of the camera, then the rest, and within a band the nearest first. The camera looks along +X from
    /// <see cref="Camera"/>; an object is put "off the at-axis" by turning the direction to it about the vertical.
    /// </summary>
    [TestFixture]
    public class SendOrderTests
    {
        private static readonly Vector3 Camera = new Vector3(100f, 100f, 50f);
        private static readonly Vector3 At = Vector3.UnitX;

        /// <summary>A point <paramref name="distance"/> metres from the camera, <paramref name="degrees"/> off the at-axis, level with the camera.</summary>
        private static Vector3 Off(double degrees, float distance)
        {
            double a = degrees * Math.PI / 180.0;
            return Camera + new Vector3((float)Math.Cos(a), (float)Math.Sin(a), 0f) * distance;
        }

        private static SendBand Band(Vector3 centre, float radius = 0f, bool attachment = false, bool seated = false, Vector3? at = null)
        {
            return SendOrder.BandOf(Camera, at ?? At, centre, radius, attachment, seated);
        }

        [Test]
        public void TheFrontIsSixtyDegrees()
        {
            Assert.That(SendOrder.FrontHalfAngleDegrees, Is.EqualTo(60.0));
        }

        [Test]
        public void AnObjectStraightAheadIsInFront()
        {
            Assert.That(Band(Off(0, 30f)), Is.EqualTo(SendBand.InFront));
        }

        [Test]
        public void APointFiftyNineDegreesOffIsInFrontAndOneSixtyOneDegreesOffIsNot()
        {
            Assert.That(Band(Off(59, 30f)), Is.EqualTo(SendBand.InFront));
            Assert.That(Band(Off(-59, 30f)), Is.EqualTo(SendBand.InFront), "either side");
            Assert.That(Band(Off(61, 30f)), Is.EqualTo(SendBand.Rest));
            Assert.That(Band(Off(-61, 30f)), Is.EqualTo(SendBand.Rest), "either side");
        }

        [Test]
        public void TheDirectionIsTakenInThreeDimensions()
        {
            Vector3 above = Camera + new Vector3(0f, 0f, 30f);   // 90 degrees up from the horizontal at-axis
            Assert.That(Band(above), Is.EqualTo(SendBand.Rest));
            Vector3 slightlyAbove = Camera + new Vector3(30f, 0f, 30f);   // 45 degrees up
            Assert.That(Band(slightlyAbove), Is.EqualTo(SendBand.InFront));
        }

        [Test]
        public void ALargeObjectWhoseCentreIsSeventyDegreesOffIsInFrontWhenItsEdgeReachesInside()
        {
            // 20 m away with a 15 m radius: it covers asin(15/20) = 48.6 degrees, so its edge is at 21.4 degrees
            Assert.That(Band(Off(70, 20f), 15f), Is.EqualTo(SendBand.InFront));
            // the same centre and distance with a 3 m radius covers 8.6 degrees: its edge is at 61.4
            Assert.That(Band(Off(70, 20f), 3f), Is.EqualTo(SendBand.Rest));
        }

        [Test]
        public void AnObjectDirectlyBehindIsInTheRest()
        {
            Assert.That(Band(Off(180, 30f)), Is.EqualTo(SendBand.Rest));
            Assert.That(Band(Off(180, 30f), 5f), Is.EqualTo(SendBand.Rest), "a small radius does not reach round");
        }

        [Test]
        public void AnObjectThatHoldsTheCameraIsInFront()
        {
            Assert.That(Band(Off(180, 2f), 5f), Is.EqualTo(SendBand.InFront), "the camera is inside, whichever way the centre lies");
            Assert.That(Band(Camera, 0.5f), Is.EqualTo(SendBand.InFront), "the centre is the camera");
            Assert.That(Band(Off(180, 5f), 5f), Is.EqualTo(SendBand.InFront), "on the surface");
        }

        [Test]
        public void AZeroAtAxisPutsEveryObjectInFront()
        {
            Assert.That(Band(Off(180, 30f), at: Vector3.Zero), Is.EqualTo(SendBand.InFront));
            Assert.That(Band(Off(90, 30f), at: Vector3.Zero), Is.EqualTo(SendBand.InFront));
        }

        [Test]
        public void AnAtAxisThatIsNotAUnitVectorIsRead_AsItsDirection()
        {
            Assert.That(Band(Off(59, 30f), at: new Vector3(7f, 0f, 0f)), Is.EqualTo(SendBand.InFront));
            Assert.That(Band(Off(61, 30f), at: new Vector3(7f, 0f, 0f)), Is.EqualTo(SendBand.Rest));
        }

        [Test]
        public void AnAtAxisThatIsNotANumberIsTakenAsZero()
        {
            Assert.That(Band(Off(180, 30f), at: new Vector3(float.NaN, 0f, 0f)), Is.EqualTo(SendBand.InFront));
        }

        [Test]
        public void SittingAndAttachmentGroupsGoFirstWhateverTheirDirection()
        {
            Assert.That(Band(Off(180, 30f), seated: true), Is.EqualTo(SendBand.AttachedOrSeated));
            Assert.That(Band(Off(0, 30f), seated: true), Is.EqualTo(SendBand.AttachedOrSeated));
            Assert.That(Band(Off(180, 30f), attachment: true), Is.EqualTo(SendBand.AttachedOrSeated));
            Assert.That(Band(Off(0, 30f), attachment: true), Is.EqualTo(SendBand.AttachedOrSeated));
            Assert.That(Band(Off(180, 30f), attachment: true, at: Vector3.Zero), Is.EqualTo(SendBand.AttachedOrSeated));
        }

        // ---- the comparer

        private static SendEntry Entry(SendBand band, double key, uint id)
        {
            return new SendEntry(band, key, id, null);
        }

        private static List<SendEntry> Sample()
        {
            return new List<SendEntry>
            {
                Entry(SendBand.Rest, 4, 1),
                Entry(SendBand.InFront, 900, 2),
                Entry(SendBand.AttachedOrSeated, 0, 3),
                Entry(SendBand.InFront, 9, 4),
                Entry(SendBand.Rest, 400, 5),
                Entry(SendBand.AttachedOrSeated, 0, 6),
                Entry(SendBand.InFront, 9, 7),
            };
        }

        [Test]
        public void TheBandsComeInOrderAndTheNearestIsFirstInABand()
        {
            List<SendEntry> sorted = Sample();
            sorted.Sort(SendOrder.Comparer);

            Assert.That(sorted.Select(e => e.LocalId), Is.EqualTo(new uint[] { 3, 6, 4, 7, 2, 1, 5 }), "the attached and seated, then those in front (a tie by id), then the rest");
        }

        [Test]
        public void TheComparerIsSymmetric()
        {
            List<SendEntry> all = Sample();
            foreach (SendEntry x in all)
                foreach (SendEntry y in all)
                    Assert.That(Math.Sign(SendOrder.Comparer.Compare(x, y)), Is.EqualTo(-Math.Sign(SendOrder.Comparer.Compare(y, x))), x.LocalId + " against " + y.LocalId);
        }

        [Test]
        public void ASeatedGroupAgainstAnotherIsDecidedByTheKeyBothWays()
        {
            SendEntry near = Entry(SendBand.AttachedOrSeated, 1, 1), far = Entry(SendBand.AttachedOrSeated, 2, 2);
            Assert.That(SendOrder.Comparer.Compare(near, far), Is.LessThan(0));
            Assert.That(SendOrder.Comparer.Compare(far, near), Is.GreaterThan(0));
        }

        [Test]
        public void TheOrderIsTheSameWhateverOrderTheGroupsArriveIn()
        {
            List<SendEntry> expected = Sample();
            expected.Sort(SendOrder.Comparer);

            int permutations = 0;
            foreach (List<SendEntry> input in Permutations(Sample()))
            {
                input.Sort(SendOrder.Comparer);
                Assert.That(input.Select(e => e.LocalId), Is.EqualTo(expected.Select(e => e.LocalId)));
                permutations++;
            }
            Assert.That(permutations, Is.EqualTo(5040));
        }

        private static IEnumerable<List<T>> Permutations<T>(List<T> items)
        {
            if (items.Count <= 1)
            {
                yield return new List<T>(items);
                yield break;
            }
            for (int i = 0; i < items.Count; i++)
            {
                List<T> rest = new List<T>(items);
                T head = rest[i];
                rest.RemoveAt(i);
                foreach (List<T> tail in Permutations(rest))
                {
                    tail.Insert(0, head);
                    yield return tail;
                }
            }
        }
    }
}
