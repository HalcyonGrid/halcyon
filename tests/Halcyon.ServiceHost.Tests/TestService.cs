using System;
using System.Collections;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using Halcyon.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>The settings of the trivial service these tests host: the common keys and one of its own.</summary>
    public sealed class TestSettings : ServiceSettings
    {
        public const string SectionName = "TestService";
        public const string GoodToken = "test-service-token-0123456789";

        public TestSettings() : base(SectionName, 0)
        {
            ListenAddress = "127.0.0.1";
            Token = GoodToken;
        }

        public string Custom { get; set; } = "default";

        public override void ReadFrom(IConfigSource source)
        {
            base.ReadFrom(source);
            IConfig section = source.Configs[SectionName];
            if (section != null)
                Custom = section.GetString("custom", Custom);
        }
    }

    /// <summary>A database failure whose message holds what a real one holds: the SQL, and the text being stored.</summary>
    internal sealed class FakeDatabaseException : DbException
    {
        public FakeDatabaseException(string message) : base(message)
        {
        }
    }

    /// <summary>A trivial service on the host, in process, on a free port.</summary>
    internal static class TestService
    {
        public const string SecretSql = "INSERT INTO offlines (offlineMessage) VALUES ('the private message text')";

        public static readonly string[] CommandLineKeys = { "custom" };

        /// <summary>The service's routes: one that works, one that needs a body, and one that fails like a database call.</summary>
        public static void MapRoutes(IEndpointRouteBuilder app)
        {
            app.MapGet("/test/ok", () => "ok");
            app.MapPost("/test/echo", async (HttpContext context) =>
            {
                using (System.IO.StreamReader reader = new System.IO.StreamReader(context.Request.Body))
                    return "got " + (await reader.ReadToEndAsync()).Length;
            });
            // A request that honours its cancellation token and would otherwise take half a minute: for the request timeout.
            app.MapGet("/test/slow", async (HttpContext context) =>
            {
                await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(30), context.RequestAborted);
                return "late";
            });
            // A route that legitimately takes longer than request_timeout_seconds (a bulk hand-over) opts out of it, or sets a timeout of its own.
            app.MapGet("/test/long", async (HttpContext context) =>
            {
                await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(2.5), context.RequestAborted);
                return "long";
            }).DisableRequestTimeout();
            app.MapGet("/test/own-timeout", async (HttpContext context) =>
            {
                await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(2.5), context.RequestAborted);
                return "own";
            }).WithRequestTimeout(TimeSpan.FromSeconds(10));
            app.MapGet("/test/items/{id}", (string id) =>
            {
                throw new FakeDatabaseException(SecretSql + " -- for " + id);
#pragma warning disable CS0162
                return "unreachable";
#pragma warning restore CS0162
            });
        }

        public static ServiceDefinition<TestSettings> Definition(Action<ServiceAppBuilder> extra = null)
        {
            return new ServiceDefinition<TestSettings>(TestSettings.SectionName, "TEST SERVICE", "testservice.toml",
                source =>
                {
                    TestSettings settings = new TestSettings();
                    settings.ReadFrom(source);
                    return settings;
                },
                (builder, settings) =>
                {
                    builder.MapRoutes(MapRoutes);
                    extra?.Invoke(builder);
                }) { CommandLineKeys = CommandLineKeys };
        }

        public static ServiceApp Start(Action<ServiceAppBuilder> extra = null, Action<TestSettings> adjust = null)
        {
            TestSettings settings = new TestSettings();
            adjust?.Invoke(settings);
            ServiceApp app = ServiceProgram.CreateApp(Definition(extra), settings);
            app.Start();
            return app;
        }

        public static string BaseUrl(ServiceApp app)
        {
            return app.Addresses.First().Replace("[::]", "127.0.0.1").Replace("0.0.0.0", "127.0.0.1");
        }

        public static IDictionary NoEnvironment()
        {
            return new Hashtable();
        }
    }
}
