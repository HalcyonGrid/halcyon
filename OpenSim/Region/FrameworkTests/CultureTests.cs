using System;
using System.Globalization;
using System.Threading;
using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Types;
using NUnit.Framework;
using OpenSim.Framework;

namespace OpenSim.Region.FrameworkTests
{
    /// <summary>
    /// ADR 0025: a server running under a locale with a decimal comma must still compile scripts
    /// on its worker threads. Culture.SetCurrentCulture only sets the calling thread, so start-up
    /// also sets the default for every other thread.
    /// </summary>
    [TestFixture]
    public class CultureTests
    {
        private const string FloatScript = @"default { state_entry() { float value = 1.25; vector v = <0.5, 1.5, 2.5>; } }";

        private CultureInfo m_savedCulture;
        private CultureInfo m_savedUICulture;
        private CultureInfo m_savedThreadCulture;

        [SetUp]
        public void SaveDefaults()
        {
            m_savedCulture = CultureInfo.DefaultThreadCurrentCulture;
            m_savedUICulture = CultureInfo.DefaultThreadCurrentUICulture;
            m_savedThreadCulture = Thread.CurrentThread.CurrentCulture;
        }

        [TearDown]
        public void RestoreDefaults()
        {
            CultureInfo.DefaultThreadCurrentCulture = m_savedCulture;
            CultureInfo.DefaultThreadCurrentUICulture = m_savedUICulture;
            Thread.CurrentThread.CurrentCulture = m_savedThreadCulture;
        }

        [Test]
        public void WorkerThreadCompilesFloatLiteralsAfterStartUpSetsTheDefaultCulture()
        {
            // The operating system's culture, as new threads would inherit it.
            CultureInfo french = CultureInfo.GetCultureInfo("fr-FR");
            CultureInfo.DefaultThreadCurrentCulture = french;
            CultureInfo.DefaultThreadCurrentUICulture = french;

            Culture.SetDefaultCulture();

            string workerCulture = null;
            string workerUICulture = null;
            Exception failure = null;
            bool compiled = false;
            Thread worker = new Thread(() =>
            {
                try
                {
                    workerCulture = CultureInfo.CurrentCulture.Name;
                    workerUICulture = CultureInfo.CurrentUICulture.Name;
                    NullListener listener = new NullListener();
                    compiled = new CompilerFrontend(listener).Compile(FloatScript) != null && !listener.HasErrors();
                }
                catch (Exception e)
                {
                    failure = e;
                }
            });
            worker.Start();
            Assert.That(worker.Join(TimeSpan.FromSeconds(60)), Is.True, "worker thread did not finish");

            Assert.That(failure, Is.Null, failure?.ToString());
            Assert.That(workerCulture, Is.EqualTo("en-US"));
            Assert.That(workerUICulture, Is.EqualTo("en-US"));
            Assert.That(compiled, Is.True, "a script with float literals did not compile on the worker thread");
        }

        [Test]
        public void CompilingFloatLiteralsDoesNotDependOnTheThreadsCulture()
        {
            // The compiler itself no longer depends on the default: this thread keeps a decimal-comma culture.
            CultureInfo previous = Thread.CurrentThread.CurrentCulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                NullListener listener = new NullListener();
                Assert.That(new CompilerFrontend(listener).Compile(FloatScript), Is.Not.Null);
                Assert.That(listener.HasErrors(), Is.False);
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = previous;
            }
        }
    }
}
