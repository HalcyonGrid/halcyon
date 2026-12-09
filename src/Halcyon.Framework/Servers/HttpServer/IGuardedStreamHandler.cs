namespace Halcyon.Framework.Servers.HttpServer
{
    /// <summary>
    /// Marks a stream handler that checks a credential from the headers before it reads the body and whose body may hold what a stranger typed: the server's debug dump of an incoming request
    /// (<see cref="BaseHttpServer.DebugLevel"/> 5 and up) says "body not logged" for it, as it does for a guarded XML-RPC handler. A handler that is this also logs nothing of its body itself.
    /// </summary>
    public interface IGuardedStreamHandler
    {
    }
}
