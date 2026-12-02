using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;

namespace Halcyon.ServiceHost
{
    /// <summary>
    /// What a service built on the host exits with (docs/service-host.md, ADR 0028 point 5). A supervisor restarts on any non-zero code
    /// (the Compose grid uses <c>unless-stopped</c>, which restarts after any exit, 0 included; Kubernetes <c>Always</c> the same); the codes are for the operator reading <c>docker ps</c> or the log. docs/service-host.md.
    /// </summary>
    public static class ServiceExitCodes
    {
        /// <summary>A clean stop after SIGTERM or SIGINT.</summary>
        public const int Stopped = 0;

        /// <summary>A configuration file that cannot be read, any <see cref="ServiceSettings.Problems"/> sentence, an admin API that is enabled and cannot start, or a database the service opens that is older than its build needs or newer in its major (the schema gate, <see cref="ServiceDefinition{TSettings}.SchemaTargets"/>: the operator has to run <c>hc-database --upgrade</c>, a restart does not help, so it is not <see cref="StartFailed"/>).</summary>
        public const int BadConfiguration = 1;

        /// <summary>The service cannot listen: the address does not resolve, the port is taken or not allowed, or the admin API cannot listen where it was told to.</summary>
        public const int CannotListen = 2;

        /// <summary>Any other failure while starting: a hosted service (the shared store's connection, a probe of the database) threw, or the container could not be built.</summary>
        public const int StartFailed = 3;

        /// <summary>A thread that is not serving a request threw and nothing caught it.</summary>
        public const int Crashed = 4;

        /// <summary>A stop that failed (a hosted service threw while stopping): the same code ADR 0028 point 5 gives.</summary>
        public const int StopFailed = 1;
    }

    /// <summary>The listener cannot be opened for a reason known before Kestrel tries: the configured address does not resolve.</summary>
    public sealed class CannotListenException : Exception
    {
        public CannotListenException(string message) : base(message)
        {
        }

        public CannotListenException(string message, Exception inner) : base(message, inner)
        {
        }
    }

    /// <summary>
    /// A hosted service the service added through <see cref="ServiceAppBuilder.ConfigureServices"/> failed to start. The message names the
    /// service and the exception's type and never the exception's message, which a database error fills with SQL and values.
    /// </summary>
    public sealed class HostedServiceStartException : Exception
    {
        public HostedServiceStartException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// A hosted service the service added did not stop within <see cref="ServiceSettings.HostedServiceStopTimeout"/>. The message names the
    /// service and the budget, never anything the service said.
    /// </summary>
    public sealed class HostedServiceStopException : Exception
    {
        public HostedServiceStopException(string message) : base(message)
        {
        }
    }

    /// <summary>What may be written about an exception: its type and where it came from, never its message.</summary>
    internal static class ExceptionText
    {
        /// <summary>The exception's type name (the first inner one of an aggregate).</summary>
        public static string TypeOf(Exception e)
        {
            while (e is AggregateException aggregate && aggregate.InnerExceptions.Count > 0)
                e = aggregate.InnerExceptions[0];
            return e.GetType().Name;
        }

        /// <summary>"at Type.Method": the top frame of the stack, which names code and no data. Empty when there is none.</summary>
        public static string WhereFrom(Exception e)
        {
            while (e is AggregateException aggregate && aggregate.InnerExceptions.Count > 0)
                e = aggregate.InnerExceptions[0];
            MethodBase method = new StackTrace(e, false).GetFrame(0)?.GetMethod();
            return method == null ? String.Empty : "at " + method.DeclaringType?.Name + "." + method.Name;
        }

        /// <summary>"InvalidOperationException at Type.Method", for a log line.</summary>
        public static string Describe(Exception e)
        {
            // The host collects every hosted service's stop failure in one AggregateException; each one is described.
            if (e is AggregateException many && many.InnerExceptions.Count > 1)
                return String.Join("; ", many.InnerExceptions.Select(Describe));
            while (e is AggregateException aggregate && aggregate.InnerExceptions.Count > 0)
                e = aggregate.InnerExceptions[0];

            // The host's own exceptions carry a message written here, which names the service and a setting and nothing a service said.
            if (e is HostedServiceStopException || e is HostedServiceStartException)
                return e.Message.TrimEnd('.');

            string where = WhereFrom(e);
            return where.Length == 0 ? TypeOf(e) : TypeOf(e) + " " + where;
        }
    }
}
