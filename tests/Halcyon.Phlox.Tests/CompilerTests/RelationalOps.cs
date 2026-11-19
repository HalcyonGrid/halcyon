using NUnit.Framework;

namespace CompilerTests.CompilerUnitTests
{
    /// <summary>
    /// &lt;, &lt;=, &gt; and &gt;= compare integers and floats only. Keys, vectors, rotations and
    /// lists passed the type checker once and then emitted no code at all (the operands were never
    /// pushed, so the stack ran short): they are compile errors now, in the form every other invalid
    /// operand pair uses.
    /// </summary>
    [TestFixture]
    class RelationalOps : BaseTest
    {
        private static string Script(string type, string sample, string op) => @"
f()
{
    " + type + " a = " + sample + @";
    " + type + " b = " + sample + @";
    integer r = (a " + op + @" b);
}
default { state_entry() {} }
";

        [Test]
        public void TestIntegersAndFloatsCompare(
            [Values("<", "<=", ">", ">=")] string op,
            [Values("integer", "float")] string left,
            [Values("integer", "float")] string right)
        {
            string test = @"
f()
{
    " + left + @" a;
    " + right + @" b;
    integer r = (a " + op + @" b);
}
default { state_entry() {} }
";

            Compiler.Compile(test);
            Assert.That(Listener.ErrorCount, Is.EqualTo(0), Listener.ErrorMessages());
        }

        [Test]
        public void TestSameTypeOperandsOtherThanNumbersAreRejected(
            [Values("<", "<=", ">", ">=")] string op,
            [Values("key|\"00000000-0000-0000-0000-000000000001\"", "vector|<1.0, 2.0, 3.0>", "rotation|<0.0, 0.0, 0.0, 1.0>", "list|[1, 2.0]")] string typeAndSample)
        {
            string[] parts = typeAndSample.Split('|');
            string type = parts[0];

            Compiler.Compile(Script(type, parts[1], op));
            Assert.That(Listener.ErrorCount, Is.GreaterThan(0));
            Assert.That(Listener.MessagesContain("'" + op + "' is not a valid operation between " + type + " and " + type), Is.True, Listener.ErrorMessages());
        }

        [Test]
        public void TestTheMessageNamesTheOperandsPosition()
        {
            Compiler.Compile(Script("vector", "<1.0, 2.0, 3.0>", "<"));
            Assert.That(Listener.ErrorMessages(), Does.Contain("line 6:17 '<' is not a valid operation between vector and vector"));
        }

        [Test]
        public void TestStringsAndMixedTypesKeepTheirMessages()
        {
            Compiler.Compile(@"
f() { string a; string b; integer r = (a < b); }
g() { integer a; vector b; integer r = (a < b); }
default { state_entry() {} }
");
            Assert.That(Listener.MessagesContain("strings can not be compared with < or >"), Is.True);
            Assert.That(Listener.MessagesContain("relational operators require arguments of the same type"), Is.True);
            Assert.That(Listener.MessagesContain("is not a valid operation"), Is.False);
        }
    }
}
