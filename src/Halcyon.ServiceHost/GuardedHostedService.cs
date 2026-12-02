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
    /// <item>a failure of <c>StartingAsync</c>, <c>StartAsync</c> or <c>StartedAsync</c> is a <see cref="HostedServiceStartException"/> (the
    /// type and the top frame), and exit code 3;</item>
    /// <item>a <see cref="BackgroundService"/> whose <c>ExecuteAsync</c> faults after start-up (a store's reconnect loop that died) is logged
    /// the same way and ends the process with <see cref="ServiceExitCodes.Crashed"/>. The generic host watches that task only for a
    /// <c>BackgroundService</c> it holds itself, and this wrapper is not one, so without this a dead background service is silent: the process
    /// keeps answering readiness 200 with nothing behind it.</item>
    /// </list>
    /// Each stop hook has a budget of its own (<see cref="ServiceSettings.HostedServiceStopTimeout"/>), not what is left of Kestrel's.
    /// The wrapper is an <see cref="IHostedLifecycleService"/> whatever the inner service is, and forwards the four hooks to it when it is one
    /// too (the .NET 8 way to connect before anything listens); a service written to that interface would otherwise never be initialised.
    /// </summary>
    internal sealed class GuardedHostedService : IHostedLifecycleService, IAsyncDisposable
    {
        private readonly IServiceProvider m_provider;
        private readonly ServiceDescriptor m_descriptor;
        private readonly string m_tag;
        private readonly TimeSpan m_stopBudget;
        private IHostedService m_inner;
        private string m_name;
        private volatile bool m_stopping;

        public GuardedHostedService(IServiceProvider provider, ServiceDescriptor descriptor, string tag, TimeSpan stopBudget)
        {
            m_provider = provider;
            m_descriptor = descriptor;
            m_tag = tag;
            m_stopBudget = stopBudget;
            m_name = descriptor.ImplementationType?.Name ?? descriptor.ImplementationInstance?.GetType().Name ?? "a hosted service";
        }

        /// <summary>The inner service, made the first time anything needs it (the host calls <c>StartingAsync</c> before <c>StartAsync</c>).</summary>
        private IHostedService Inner()
        {
            if (m_inner == null)
            {
                m_inner = m_descriptor.ImplementationInstance as IHostedService
                    ?? m_descriptor.ImplementationFactory?.Invoke(m_provider) as IHostedService
                    ?? (IHostedService)ActivatorUtilities.CreateInstance(m_provider, m_descriptor.ImplementationType);
                m_name = m_inner.GetType().Name;
            }

            return m_inner;
        }

        /// <summary>One start-up step of the inner service, with its failure mapped to <see cref="HostedServiceStartException"/>.</summary>
        private async Task Starting(Func<IHostedService, Task> step)
        {
            try
            {
                Task task = step(Inner());
                if (task != null)
                    await task;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                throw new HostedServiceStartException("The hosted service " + m_name + " failed to start: " + ExceptionText.Describe(e) + ".");
            }
        }

        public Task StartingAsync(CancellationToken cancellationToken)
        {
            return Starting(inner => (inner as IHostedLifecycleService)?.StartingAsync(cancellationToken));
        }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            await Starting(inner => inner.StartAsync(cancellationToken));

            if (m_inner is BackgroundService background && background.ExecuteTask != null)
            {
                string service = m_name;
                _ = background.ExecuteTask.ContinueWith(task => OnBackgroundServiceFaulted(service, task.Exception),
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }

        public Task StartedAsync(CancellationToken cancellationToken)
        {
            return Starting(inner => (inner as IHostedLifecycleService)?.StartedAsync(cancellationToken));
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

        // The stop hooks ignore the token the host passes and use a budget of their own. The host hands every hosted service one token, cancelled
        // when shutdown_timeout_seconds ends, and Kestrel stops first and uses all of that time when a request never ends: a store stopped after it
        // would be given a token that is already cancelled, exactly when it most needs to flush.

        public Task StoppingAsync(CancellationToken cancellationToken)
        {
            m_stopping = true;
            return WithinTheBudget(token => (m_inner as IHostedLifecycleService)?.StoppingAsync(token));
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            m_stopping = true;
            return WithinTheBudget(token => m_inner?.StopAsync(token));
        }

        public Task StoppedAsync(CancellationToken cancellationToken)
        {
            return WithinTheBudget(token => (m_inner as IHostedLifecycleService)?.StoppedAsync(token));
        }

        /// <summary>
        /// Runs one stop hook with a token that is cancelled when the budget is spent, and gives up on it when it ignores the token: the stop of a
        /// store that never ends would otherwise hold the process until its supervisor kills it. What the hook throws (not the timeout) is left as
        /// it is, for the host to collect; the timeout is a <see cref="HostedServiceStopException"/> that says so and names no exception type.
        /// </summary>
        private async Task WithinTheBudget(Func<CancellationToken, Task> hook)
        {
            using (CancellationTokenSource budget = new CancellationTokenSource(m_stopBudget))
            using (CancellationTokenSource giveUp = new CancellationTokenSource())
            {
                Task task = hook(budget.Token) ?? Task.CompletedTask;
                Task timeout = Task.Delay(m_stopBudget, giveUp.Token);
                Task first = await Task.WhenAny(task, timeout);
                giveUp.Cancel();

                if (first == timeout)
                    throw TimedOut();

                try
                {
                    await task;
                }
                catch (OperationCanceledException) when (budget.IsCancellationRequested)
                {
                    throw TimedOut();
                }
            }
        }

        private HostedServiceStopException TimedOut()
        {
            return new HostedServiceStopException("The hosted service " + m_name + " did not stop within " + m_stopBudget.TotalSeconds + " s (hosted_service_stop_timeout_seconds)");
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
