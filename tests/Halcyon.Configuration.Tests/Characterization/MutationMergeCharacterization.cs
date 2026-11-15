using System;
using NUnit.Framework;

namespace Halcyon.Configuration.Tests.Characterization
{
    /// <summary>Set, Remove, AddSection, Merge and the order things come back in.</summary>
    public class MutationMergeCharacterization : EngineTestBase
    {
        public MutationMergeCharacterization(IConfigEngine engine) : base(engine) { }

        [Test]
        public void SetOnAMissingKeyAddsItAtTheEnd()
        {
            IConfigSection s = Section("[S]\na = 1\nb = 2\n", "S");
            s.Set("c", 3);
            Assert.That(s.Keys, Is.EqualTo(new[] { "a", "b", "c" }));
            Assert.That(s.Get("c"), Is.EqualTo("3"));
        }

        [Test]
        public void SetOnAnExistingKeyReplacesTheValueInPlace()
        {
            IConfigSection s = Section("[S]\na = 1\nb = 2\n", "S");
            s.Set("a", "changed");
            Assert.That(s.Keys, Is.EqualTo(new[] { "a", "b" }));
            Assert.That(s.Get("a"), Is.EqualTo("changed"));
        }

        [Test]
        public void SetStoresTheTextOfTheValueSoAnythingIsAString()
        {
            IConfigSection s = Engine.NewEmpty().AddSection("S");
            s.Set("n", 12);
            s.Set("o", new Uri("http://example.org/x"));
            Assert.That(s.Get("n"), Is.EqualTo("12"));
            Assert.That(s.Get("o"), Is.EqualTo("http://example.org/x"));
        }

        [Test]
        public void SetNullThrowsArgumentNullException()
        {
            IConfigSection s = Engine.NewEmpty().AddSection("S");
            Assert.That(Outcome(() => { s.Set("k", null); return 0; }), Is.EqualTo("throws ArgumentNullException"));
        }

        [Test]
        public void RemoveDeletesTheKeyAndIgnoresAMissingOne()
        {
            IConfigSection s = Section("[S]\na = 1\nb = 2\n", "S");
            s.Remove("a");
            s.Remove("nope");
            Assert.That(s.Keys, Is.EqualTo(new[] { "b" }));
            Assert.That(s.Contains("a"), Is.False);
        }

        [Test]
        public void RemoveNullThrowsArgumentNullException()
        {
            IConfigSection s = Section("[S]\na = 1\n", "S");
            Assert.That(Outcome(() => { s.Remove(null); return 0; }), Is.EqualTo("throws ArgumentNullException"));
        }

        [Test]
        public void ARemovedKeyThatIsSetAgainGoesToTheEnd()
        {
            IConfigSection s = Section("[S]\na = 1\nb = 2\n", "S");
            s.Remove("a");
            s.Set("a", "back");
            Assert.That(s.Keys, Is.EqualTo(new[] { "b", "a" }));
        }

        [Test]
        public void AddSectionAddsAnEmptySectionAtTheEnd()
        {
            IConfigDoc doc = Ini("[A]\nk = v\n");
            IConfigSection added = doc.AddSection("B");
            Assert.That(added.Keys, Is.Empty);
            Assert.That(doc.SectionNames, Is.EqualTo(new[] { "A", "B" }));
        }

        [Test]
        public void AddSectionThatExistsThrowsArgumentException()
        {
            IConfigDoc doc = Ini("[A]\nk = v\n");
            Assert.That(Outcome(() => doc.AddSection("A")), Is.EqualTo("throws ArgumentException"));
        }

        [Test]
        public void MergeAddsNewSectionsAndCopiesKeysIntoExistingOnes_LaterWins()
        {
            IConfigDoc baseDoc = Ini("[A]\nx = base\ny = base\n[B]\nonly = base\n");
            IConfigDoc over = Ini("[A]\nx = over\nz = over\n[C]\nnew = over\n");
            baseDoc.Merge(over);

            Assert.That(baseDoc.SectionNames, Is.EqualTo(new[] { "A", "B", "C" }));
            IConfigSection a = baseDoc.Section("A");
            Assert.That(a.Get("x"), Is.EqualTo("over"), "the merged-in value wins");
            Assert.That(a.Get("y"), Is.EqualTo("base"), "keys only in the base stay: a section is merged, not replaced");
            Assert.That(a.Get("z"), Is.EqualTo("over"));
            Assert.That(a.Keys, Is.EqualTo(new[] { "x", "y", "z" }));
            Assert.That(baseDoc.Section("B").Get("only"), Is.EqualTo("base"));
            Assert.That(baseDoc.Section("C").Get("new"), Is.EqualTo("over"));
        }

        [Test]
        public void MergeIsNotUndoneByLaterChangesToTheSourceForAnExistingSection()
        {
            IConfigDoc baseDoc = Ini("[A]\nx = base\n");
            IConfigDoc over = Ini("[A]\nx = over\n");
            baseDoc.Merge(over);
            over.Section("A").Set("x", "changed later");
            Assert.That(baseDoc.Section("A").Get("x"), Is.EqualTo("over"), "values were copied into the existing section");
        }

        [Test]
        public void ASectionOnlyInTheMergedSourceIsSharedNotCopied_NiniQuirk()
        {
            IConfigDoc baseDoc = Ini("[A]\nx = 1\n");
            IConfigDoc over = Ini("[C]\nnew = 1\n");
            baseDoc.Merge(over);
            over.Section("C").Set("new", "changed later");
            if (IsNini)
            {
                // Merge adds the very same IConfig object, so a later Set through either document shows in both.
                Assert.That(baseDoc.Section("C").Get("new"), Is.EqualTo("changed later"));
            }
            // Deliberate difference: Halcyon.Configuration copies, so documents never alias each other.
        }

        [Test]
        public void MergingTheSameSourceTwiceWhenItBroughtANewSection()
        {
            IConfigDoc baseDoc = Ini("[A]\nx = 1\n");
            IConfigDoc over = Ini("[A]\nx = 2\n[B]\ny = 3\n");
            baseDoc.Merge(over);
            string second = Outcome(() => { baseDoc.Merge(over); return 0; });
            if (IsNini)
            {
                // The shared [B] object is already in the collection: "IConfig already exists".
                Assert.That(second, Is.EqualTo("throws ArgumentException"));
            }
            else
            {
                // Deliberate difference: a second merge is harmless.
                Assert.That(second, Does.Not.StartWith("throws"));
            }
        }

        [Test]
        public void SectionLookupOfAMissingNameIsNull()
        {
            Assert.That(Ini("[A]\n").Section("Z"), Is.Null);
        }
    }
}
