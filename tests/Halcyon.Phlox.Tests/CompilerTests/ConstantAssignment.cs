using NUnit.Framework;

namespace CompilerTests.CompilerUnitTests
{
    /// <summary>
    /// A predefined constant (TRUE, FALSE, PI, STATUS_PHYSICS, ZERO_VECTOR ...) is not a variable:
    /// assigning to it, or incrementing or decrementing it, used to compile to a store at global
    /// index -1. It is a compile error now, in the form the checker uses for any other operand that
    /// cannot be assigned to: <c>'NAME' is not assignable</c>.
    /// </summary>
    [TestFixture]
    class ConstantAssignment : BaseTest
    {
        private static string Script(string statement) => @"
f()
{
    " + statement + @"
}
default { state_entry() {} }
";

        [TestCase("TRUE = 1;", "TRUE")]
        [TestCase("FALSE = 1;", "FALSE")]
        [TestCase("TRUE++;", "TRUE")]
        [TestCase("++TRUE;", "TRUE")]
        [TestCase("FALSE--;", "FALSE")]
        [TestCase("--FALSE;", "FALSE")]
        [TestCase("PI += 1.0;", "PI")]
        [TestCase("PI *= 2;", "PI")]
        [TestCase("PI /= 2;", "PI")]
        [TestCase("STATUS_PHYSICS = 3;", "STATUS_PHYSICS")]
        [TestCase("LINK_SET--;", "LINK_SET")]
        [TestCase("NULL_KEY = \"\";", "NULL_KEY")]
        [TestCase("ZERO_VECTOR = <1.0, 1.0, 1.0>;", "ZERO_VECTOR")]
        [TestCase("ZERO_ROTATION = <0.0, 0.0, 0.0, 1.0>;", "ZERO_ROTATION")]
        [TestCase("ZERO_VECTOR.x = 1.0;", "ZERO_VECTOR")]
        [TestCase("ZERO_ROTATION.s += 1.0;", "ZERO_ROTATION")]
        [TestCase("ZERO_VECTOR.x++;", "ZERO_VECTOR")]
        [TestCase("integer r = (TRUE = 2);", "TRUE")]
        [TestCase("integer r = TRUE++;", "TRUE")]
        [TestCase("integer r = --TRUE;", "TRUE")]
        public void TestAssigningToAConstantIsRejected(string statement, string name)
        {
            Compiler.Compile(Script(statement));

            Assert.That(Listener.ErrorCount, Is.GreaterThan(0), "compiled: " + statement);
            Assert.That(Listener.MessagesContain("'" + name + "' is not assignable"), Is.True, Listener.ErrorMessages());
        }

        [Test]
        public void TestTheMessageNamesTheConstantsPosition()
        {
            Compiler.Compile(Script("TRUE = 1;"));
            Assert.That(Listener.ErrorMessages(), Does.Contain("line 4:4 'TRUE' is not assignable"));
        }

        [Test]
        public void TestReadingConstantsAndAssigningVariablesStillCompiles()
        {
            Compiler.Compile(@"
integer g = TRUE;
float h = PI * 2;
f(integer p)
{
    integer x = TRUE;
    x = FALSE;
    x++;
    --x;
    x += STATUS_PHYSICS;
    vector v = ZERO_VECTOR;
    v.x = PI;
    v.y++;
    g = p;
    h *= 2;
}
default { state_entry() {} }
");
            Assert.That(Listener.ErrorCount, Is.EqualTo(0), Listener.ErrorMessages());
        }

        [Test]
        public void TestALocalThatShadowsAConstantIsStillAVariable()
        {
            // the compiler lets a local take a constant's name; it is a variable in its scope and assignable
            Compiler.Compile(Script("integer TRUE = 5; TRUE = 6; TRUE++;"));
            Assert.That(Listener.ErrorCount, Is.EqualTo(0), Listener.ErrorMessages());
        }

        [Test]
        public void TestAParameterThatShadowsAConstantIsStillAVariable()
        {
            Compiler.Compile(@"
f(integer PI)
{
    PI = 3;
    PI++;
}
default { state_entry() {} }
");
            Assert.That(Listener.ErrorCount, Is.EqualTo(0), Listener.ErrorMessages());
        }
    }
}
