// NUnit 4 moved the classic assertions (Assert.AreEqual, Assert.IsTrue, ...) to ClassicAssert,
// which still derives from Assert. Aliasing keeps the existing fixtures compiling unchanged;
// new tests should prefer the constraint model (Assert.That).
global using Assert = NUnit.Framework.Legacy.ClassicAssert;
