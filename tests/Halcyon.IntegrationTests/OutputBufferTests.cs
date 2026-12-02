using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    [TestFixture]
    public class OutputBufferTests
    {
        [Test]
        public void ALineIsFoundOnlyWhenTheWholeLineMatches()
        {
            OutputBuffer buffer = new OutputBuffer();
            buffer.Add("12:00:00 - [GROUPS]: Dropped abc from session 123");

            Assert.That(buffer.HasLine(new Regex(@"\d\d:\d\d:\d\d - \[GROUPS\]: Dropped abc from session \d+")), Is.True);
            Assert.That(buffer.HasLine(new Regex(@"\[GROUPS\]: Dropped abc")), Is.False, "a piece of a line is not the line");
            Assert.That(buffer.HasLine(new Regex(@".*Dropped abc from session 12")), Is.False, "nor a line that only starts like one");
            Assert.That(buffer.HasLine(new Regex(@".*Dropped abcd.*")), Is.False, "nor a longer id");
        }

        [Test]
        public void TheBufferIsBoundedAndKeepsTheNewestLines()
        {
            OutputBuffer buffer = new OutputBuffer(1000);
            for (int i = 0; i < 500; i++)
                buffer.Add("line number " + i);

            Assert.That(buffer.LineCount, Is.LessThan(100), "about a thousand characters");
            Assert.That(buffer.HasLine(new Regex("line number 499")), Is.True, "the newest is there");
            Assert.That(buffer.HasLine(new Regex("line number 0")), Is.False, "the oldest went");
            Assert.That(buffer.ToString(), Does.Contain("line number 499"));
        }

        [Test]
        public void TheDefaultLimitIsLargerThanARunNeeds()
        {
            Assert.That(OutputBuffer.DefaultLimit, Is.GreaterThanOrEqualTo(64 * 1024 * 1024));
        }
    }
}
