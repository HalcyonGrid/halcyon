using System;
using System.IO;
using log4net.Config;
using log4net.Repository;

namespace Halcyon.ServiceHost
{
    /// <summary>
    /// Applies the executable's log4net configuration (its <c>app.config</c>, which the build copies beside it as <c>&lt;name&gt;.dll.config</c>) and
    /// says so when there is none. log4net with nothing to configure drops every message without a word, so a service built without that
    /// file has no log and nothing to say why; the host's own warning is the one line that cannot go through log4net, so it goes to standard error.
    /// </summary>
    public static class ServiceLogging
    {
        /// <summary>Configures the repository from the application configuration file; warns on <paramref name="standardError"/> when that leaves it without an appender.</summary>
        /// <returns>True when the repository has an appender, so the service will have a log.</returns>
        public static bool Configure(ILoggerRepository repository, string tag, TextWriter standardError)
        {
            XmlConfigurator.Configure(repository);
            if (HasAnAppender(repository))
                return true;

            standardError.WriteLine("[" + tag + "]: no log4net configuration was found for this executable, so the service has no log: nothing it logs is written anywhere. "
                + "Add an app.config with a <log4net> section to the service's project (copy Halcyon.OfflineMessages's; docs/service-host.md, \"Building a service\").");
            return false;
        }

        /// <summary>True when the repository has at least one appender anywhere in its hierarchy (the root's counts).</summary>
        public static bool HasAnAppender(ILoggerRepository repository)
        {
            return repository.GetAppenders().Length > 0;
        }
    }
}
