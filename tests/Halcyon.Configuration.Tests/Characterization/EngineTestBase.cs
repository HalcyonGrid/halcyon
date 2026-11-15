using System;
using NUnit.Framework;

namespace Halcyon.Configuration.Tests.Characterization
{
    /// <summary>
    /// Base of every characterization fixture: it runs once per engine. A test that pins something the two
    /// engines do differently branches on <see cref="IsNini"/> and says why in a comment, so the list of
    /// deliberate differences is greppable ("Deliberate difference").
    /// </summary>
    [TestFixtureSource(typeof(Engines), nameof(Engines.All))]
    public abstract class EngineTestBase
    {
        protected readonly IConfigEngine Engine;

        protected EngineTestBase(IConfigEngine engine)
        {
            Engine = engine;
        }

        protected bool IsNini { get { return Engine is NiniEngine; } }

        protected IConfigDoc Ini(string text) { return Engine.ParseIni(text); }

        protected IConfigSection Section(string ini, string name)
        {
            IConfigSection section = Ini(ini).Section(name);
            Assert.That(section, Is.Not.Null, "section [" + name + "]");
            return section;
        }

        /// <summary>What a call did: its value, or the type of the exception it threw.</summary>
        protected static string Outcome(Func<object> call)
        {
            try
            {
                object value = call();
                return value == null ? "null" : value.GetType().Name + ":" + Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (Exception e)
            {
                return "throws " + e.GetType().Name;
            }
        }
    }
}
