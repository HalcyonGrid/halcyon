using Halcyon.ServiceHost;

namespace Halcyon.GridPages
{
    /// <summary>
    /// The grid pages process's executable. Reads <c>gridpages.toml</c> from <c>Util.configDir()</c> (or the file <c>-config</c> names), then
    /// <c>HALCYON__GRIDPAGES__KEY</c> variables and the command line over it (ADR 0016); everything else, from the health endpoints to the shutdown
    /// drain, is <see cref="ServiceProgram"/> (docs/service-host.md).
    /// </summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            return ServiceProgram.Run(args, GridPagesService.Definition);
        }
    }
}
