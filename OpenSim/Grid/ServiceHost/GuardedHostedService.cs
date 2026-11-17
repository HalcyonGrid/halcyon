using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Halcyon.ServiceHost
{
    /// <summary>
    /// A service's own hosted service, created when the host starts it, as the host sees it. Two things are guarded, both so that nothing a
    /// hosted service throws reaches a log as a message (a database error carries SQL and values) or ends the process as a runtime abort:
    /// <list type="bullet">
    /// <item>a failure of <c>StartAsync</c> is a <see cref="HostedServiceStartException"/> (the type and the top frame), and exit code 3;</item>
    /// <item>a <see cref="BackgroundService"/> whose <c>ExecuteAsync</c> faults after start-up (a store's reconnect loop that died) is logged
    /// the same way and ends the process with <see cref="ServiceExitCodes.Crashed"/>. The generic host watches that task only for a
    /// <c>BackgroundService</c> it holds itself, and this wrapper is not one, so without this a dead background service is silent: the process
    /// keeps answering readiness 200 with nothing behind it.</item>
    /// </list>
    /// </summary>
    internal sealed class GuardedHostedService : IHostedService, IAsyncDisposable
    {
        private readonly IServiceProvider m_provider;
        private readonly ServiceDescriptor m_descriptor;
        private readonly string m_tag;
        private IHostedService m_inner;
        private volatile bool m_stopping;

        public GuardedHostedService(IServiceProvider provider, ServiceDescriptor descriptor, string tag)
        {
            m_provider = provider;
            m_descriptor = descriptor;
            m_tag = tag;
        }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            string name = m_descriptor.ImplementationType?.Name ?? m_descriptor.ImplementationInstance?.GetType().Name ?? "a hosted service";
            try
            {
                m_inner = m_descriptor.ImplementationInstance as IHostedService
                    ?? m_descriptor.ImplementationFactory?.Invoke(m_provider) as IHostedService
                    ?? (IHostedService)ActivatorUtilities.CreateInstance(m_provider, m_descriptor.ImplementationType);
                name = m_inner.GetType().Name;
                await m_inner.StartAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                throw new HostedServiceStartException("The hosted service " + name + " failed to start: " + ExceptionText.Describe(e) + ".");
            }

            if (m_inner is BackgroundService background && background.ExecuteTask != null)
            {
                string service = name;
                _ = background.ExecuteTask.ContinueWith(task => OnBackgroundServiceFaulted(service, task.Exception),
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }

        private void OnBackgroundServiceFaulted(string service, Exception exception)
        {
            if (m_stopping)
            {
                // It failed while the process was already stopping: the stop is not made a crash, but it is not hidden either.
                CrashHandler.Log.ErrorFormat("[{0}]: The hosted service {1} failed while stopping: {2}.", m_tag, service, ExceptionText.Describe(exception));
                return;
            }

            CrashHandler.Crash(m_tag, "The hosted service " + service + " failed after it had started: " + ExceptionText.Describe(exception));
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            m_stopping = true;
            return m_inner == null ? Task.CompletedTask : m_inner.StopAsync(cancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            if (m_inner is IAsyncDisposable asyncDisposable)
                await asyncDisposable.DisposeAsync();
            else if (m_inner is IDisposable disposable)
                disposable.Dispose();
        }
    }
}
