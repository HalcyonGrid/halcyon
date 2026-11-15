using System;
using NUnit.Framework;

namespace Halcyon.Configuration.Tests.Characterization
{
    /// <summary>
    /// Base of every characterization fixture. The behaviours were captured from nini-core 0.9.2.16 while it was
    /// still in the repository (brief 07, stage 1) and are pinned here for <see cref="LegacyIniConfigSource"/>; a
    /// "Deliberate difference" comment marks each place the layer departs from what Nini did.
    /// </summary>
    [TestFixtureSource(typeof(Engines), nameof(Engines.All))]
    public abstract class EngineTestBase
    {
        protected readonly IConfigEngine Engine;

        protected EngineTestBase(IConfigEngine engine)
        {
            Engine = engine;
        }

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
