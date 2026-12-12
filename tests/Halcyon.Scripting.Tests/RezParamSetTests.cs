using System;
using System.Linq;
using Halcyon.Phlox.Types;
using Halcyon.Scripting;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The list of <c>llRezObjectWithParams</c> (handoff brief 105 batch S1-4), read by a pure parser before anything is rezzed. SECURITY: the list is a script's, so every entry is checked: an
    /// identifier this build does not know, a missing or mistyped argument and a number that is not finite refuse the whole list (nothing is rezzed, no no-copy item is used up), an unknown flag bit is
    /// ignored, the start string is cut at 1024 bytes, and a later entry for the same identifier replaces an earlier one.
    /// </summary>
    [TestFixture]
    public class RezParamSetTests
    {
        private const int Param = 0, Flags = 1, Pos = 2, Rot = 3, Vel = 4, Accel = 5, Omega = 7, Damage = 8, Sound = 9, SoundCollide = 10, LockAxes = 11, DamageType = 12, ParamString = 13;

        private static RezParamSet Parse(params object[] options)
        {
            Assert.That(RezParamSet.TryParse(new LSLList(options), out RezParamSet set, out string problem), Is.True, problem);
            return set;
        }

        private static string Refused(params object[] options)
        {
            Assert.That(RezParamSet.TryParse(new LSLList(options), out RezParamSet set, out string problem), Is.False);
            Assert.That(set, Is.Null);
            Assert.That(problem, Is.Not.Empty);
            return problem;
        }

        [Test]
        public void AnEmptyListIsTheDefaults()
        {
            RezParamSet set = Parse();

            Assert.That(set.StartParam, Is.Zero);
            Assert.That(set.Flags, Is.Zero);
            Assert.That(set.HasPos, Is.False, "the position is the rezzer's");
            Assert.That(set.HasRot, Is.False);
            Assert.That(set.HasVel, Is.False);
            Assert.That(set.HasAccel, Is.False);
            Assert.That(set.HasOmega, Is.False);
            Assert.That(set.HasSound, Is.False);
            Assert.That(set.HasCollideSound, Is.False);
            Assert.That(set.HasLockAxes, Is.False);
            Assert.That(set.StartString, Is.Null);
        }

        [Test]
        public void EveryParameterIsReadWithItsArguments()
        {
            RezParamSet set = Parse(
                Param, 77,
                Flags, 0x2 | 0x4,
                Pos, new Vector3(1, 2, 3), 1, 0,
                Rot, new Quaternion(0f, 0f, 0.7071068f, 0.7071068f), 1,
                Vel, new Vector3(4, 5, 6), 1, 1,
                Accel, new Vector3(7, 8, 9), 1,
                Omega, new Vector3(0, 0, 1), 1, 3.5f, 0.5f,
                Sound, "whoosh", 0.75f, 1,
                SoundCollide, "thud", 0.5f,
                LockAxes, new Vector3(1, 1, 0),
                ParamString, "start");

            Assert.That(set.StartParam, Is.EqualTo(77));
            Assert.That(set.Flags, Is.EqualTo(0x6));
            Assert.That((set.HasPos, set.Pos, set.PosRelative, set.PosAtRoot), Is.EqualTo((true, new Vector3(1, 2, 3), true, false)));
            Assert.That(set.HasRot, Is.True);
            Assert.That(set.RotRelative, Is.True);
            Assert.That(set.Rot.Z, Is.EqualTo(0.7071068f).Within(1e-6f));
            Assert.That((set.HasVel, set.Vel, set.VelLocal, set.VelInherit), Is.EqualTo((true, new Vector3(4, 5, 6), true, true)));
            Assert.That((set.HasAccel, set.Accel, set.AccelLocal), Is.EqualTo((true, new Vector3(7, 8, 9), true)));
            Assert.That((set.HasOmega, set.OmegaAxis, set.OmegaLocal, set.OmegaSpin, set.OmegaGain), Is.EqualTo((true, new Vector3(0, 0, 1), true, 3.5f, 0.5f)));
            Assert.That((set.HasSound, set.Sound, set.SoundVolume, set.SoundLoop), Is.EqualTo((true, "whoosh", 0.75f, true)));
            Assert.That((set.HasCollideSound, set.CollideSound, set.CollideVolume), Is.EqualTo((true, "thud", 0.5f)));
            Assert.That((set.HasLockAxes, set.LockAxes), Is.EqualTo((true, new Vector3(1, 1, 0))));
            Assert.That(set.StartString, Is.EqualTo("start"));
        }

        [Test]
        public void ANumberWhereAFloatIsWantedMayBeAnIntegerButNotTheOtherWayRound()
        {
            Assert.That(Parse(Omega, Vector3.UnitZ, 0, 3, 1).OmegaSpin, Is.EqualTo(3f), "an integer spin is a float");
            Refused(Param, 1.5f);
            Refused(Pos, Vector3.Zero, 1.5f, 0);
        }

        [Test]
        public void AnUnknownIdentifierRefusesTheWholeList()
        {
            Refused(Param, 1, 99, 5);
            Refused(-1, 5);
            Refused(6, 5);                                // 6 is no parameter
            Refused(14, 5);
        }

        [Test]
        public void TheDamageAndItsTypeAreReadAsTheirOwnParameters()
        {
            RezParamSet none = Parse();
            Assert.That((none.HasDamage, none.HasDamageType), Is.EqualTo((false, false)), "left alone: the prims keep what they had");

            RezParamSet both = Parse(Damage, 25.5f, DamageType, 5);
            Assert.That((both.HasDamage, both.Damage, both.HasDamageType, both.DamageType), Is.EqualTo((true, 25.5f, true, 5)));

            RezParamSet one = Parse(DamageType, -1);
            Assert.That((one.HasDamage, one.HasDamageType, one.DamageType), Is.EqualTo((false, true, -1)), "the amount alone, or the type alone");

            Assert.That(Parse(Damage, 3).Damage, Is.EqualTo(3f), "an integer is a float");
            Assert.That(Parse(Damage, 1f, Damage, 2f).Damage, Is.EqualTo(2f), "a later entry replaces an earlier one");
            Assert.That(Parse(Damage, 500f).Damage, Is.EqualTo(500f), "the limit of 100 is applied to the prims, not to the list");
        }

        [Test]
        public void ADamageThatIsNotANumberOrATypeThatIsNotAnIntegerRefusesTheWholeList()
        {
            Refused(Damage, "5");
            Refused(Damage);
            Refused(DamageType, 1.5f);
            Refused(DamageType, "1");
            Refused(DamageType);
            Refused(Damage, float.NaN);
            Refused(Damage, float.PositiveInfinity);
        }

        [Test]
        public void AMissingOrMistypedArgumentRefusesTheWholeList()
        {
            Refused(Param);                                           // nothing after it
            Refused(Pos, new Vector3(1, 2, 3), 1);                    // one argument short
            Refused(Pos, "<1,2,3>", 1, 0);                            // a string is not a vector, however it reads
            Refused(Rot, Vector3.Zero, 0);                            // a vector is not a rotation
            Refused(Vel, Quaternion.Identity, 0, 0);
            Refused(ParamString, 12);                                 // an integer is not a string
            Refused(Sound, 1, 1f, 0);
            Refused(Param, "5");                                      // an integer is an integer
            Refused(new object[] { Vector3.Zero }.Cast<object>().ToArray());   // an identifier that is not an integer
        }

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        public void ANumberThatIsNotFiniteRefusesTheWholeList(float bad)
        {
            Refused(Pos, new Vector3(bad, 0, 0), 0, 0);
            Refused(Pos, new Vector3(0, bad, 0), 0, 0);
            Refused(Rot, new Quaternion(0, 0, bad, 1), 0);
            Refused(Vel, new Vector3(0, 0, bad), 0, 0);
            Refused(Accel, new Vector3(bad, 0, 0), 0);
            Refused(Omega, Vector3.UnitZ, 0, bad, 1f);
            Refused(Omega, Vector3.UnitZ, 0, 1f, bad);
            Refused(Omega, new Vector3(bad, 0, 0), 0, 1f, 1f);
            Refused(Sound, "s", bad, 0);
            Refused(SoundCollide, "s", bad);
            Refused(LockAxes, new Vector3(bad, 0, 0));
        }

        [Test]
        public void AnUnknownFlagBitIsIgnoredAndTheKnownOnesAreKept()
        {
            Assert.That(Parse(Flags, -1).Flags, Is.EqualTo(0xFF), "only the eight documented bits");
            Assert.That(Parse(Flags, 0x100 | 0x1).Flags, Is.EqualTo(0x1));
            Assert.That(Parse(Flags, int.MinValue).Flags, Is.Zero);
        }

        [Test]
        public void ARotationIsNormalisedAndAZeroOneIsTheIdentity()
        {
            RezParamSet scaled = Parse(Rot, new Quaternion(0f, 0f, 3f, 3f), 0);
            Assert.That(scaled.Rot.Z, Is.EqualTo(0.7071068f).Within(1e-6f));
            Assert.That(scaled.Rot.W, Is.EqualTo(0.7071068f).Within(1e-6f));

            Assert.That(Parse(Rot, new Quaternion(0f, 0f, 0f, 0f), 0).Rot, Is.EqualTo(Quaternion.Identity));
        }

        [Test]
        public void AFlagIntegerIsAnyInteger()
        {
            Assert.That(Parse(Pos, Vector3.Zero, 5, -3).PosRelative, Is.True, "any nonzero is TRUE");
            Assert.That(Parse(Pos, Vector3.Zero, 5, -3).PosAtRoot, Is.True);
            Assert.That(Parse(Pos, Vector3.Zero, 0, 0).PosRelative, Is.False);
        }

        [Test]
        public void TheStartStringIsCutAt1024BytesBetweenCharacters()
        {
            Assert.That(Parse(ParamString, new string((char)97, 3000)).StartString.Length, Is.EqualTo(1024));
            Assert.That(Parse(ParamString, new string('a', 1023) + "\U0001F600").StartString, Is.EqualTo(new string('a', 1023)));
            Assert.That(Parse(ParamString, "").StartString, Is.EqualTo(string.Empty), "an empty string is a string, and no string");
        }

        [Test]
        public void ALaterEntryForTheSameIdentifierReplacesAnEarlierOne()
        {
            RezParamSet set = Parse(Param, 1, Param, 2, ParamString, "first", ParamString, "second", Vel, new Vector3(1, 0, 0), 0, 0, Vel, new Vector3(0, 1, 0), 1, 0);

            Assert.That(set.StartParam, Is.EqualTo(2));
            Assert.That(set.StartString, Is.EqualTo("second"));
            Assert.That(set.Vel, Is.EqualTo(new Vector3(0, 1, 0)));
            Assert.That(set.VelLocal, Is.True);
        }

        [Test]
        public void AListLongerThanTheBoundIsRefused()
        {
            object[] many = Enumerable.Range(0, RezParamSet.MaxEntries / 2 + 1).SelectMany(i => new object[] { Param, i }).ToArray();

            Assert.That(many.Length, Is.GreaterThan(RezParamSet.MaxEntries));
            Refused(many);
            Assert.That(Parse(Enumerable.Range(0, RezParamSet.MaxEntries / 2).SelectMany(i => new object[] { Param, i }).ToArray()).StartParam, Is.EqualTo(RezParamSet.MaxEntries / 2 - 1));
        }

        [Test]
        public void TheProblemTextNeverEchoesAnythingTheScriptPassed()
        {
            string problem = Refused(Sound, "SECRET-NAME-\U0001F600", "SECRET-TOO", 0);

            Assert.That(problem, Does.Not.Contain("SECRET"));
            Assert.That(Refused(ParamString, 7), Does.Not.Contain("7"));
        }
    }
}
