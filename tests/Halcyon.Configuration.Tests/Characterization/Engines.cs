using System.Collections.Generic;

namespace Halcyon.Configuration.Tests.Characterization
{
    public static class Engines
    {
        public static IEnumerable<IConfigEngine> All()
        {
            yield return new NiniEngine();
            yield return new LayerEngine();
        }
    }
}
