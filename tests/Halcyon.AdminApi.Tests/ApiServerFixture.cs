using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.Configuration;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>An admin API server on a free loopback port, and a client for it.</summary>
    internal sealed class ApiServerFixture : IDisposable
    {
        public ApiServerFixture(Action<AdminApiSettings> configure = null, IEnumerable<AdminApiRouteGroup> groups = null, HttpMessageHandler handler = null, Func<bool> isUp = null, Halcyon.AdminApi.Tokens.ITokenStore tokenStore = null, Halcyon.AdminApi.Operations.IIdempotencyStore idempotencyStore = null)
        {
            Settings = new AdminApiSettings { Enabled = true, Listen = "127.0.0.1:0" };
            configure?.Invoke(Settings);

            Server = new AdminApiServer(Settings, groups, isUp, tokenStore, idempotencyStore: idempotencyStore);
            Server.Start();

            BaseAddress = new Uri(Server.Addresses.First());
            Http = handler == null ? new HttpClient() : new HttpClient(handler);
            Http.BaseAddress = BaseAddress;
            Http.Timeout = TimeSpan.FromSeconds(10);
        }

        public AdminApiSettings Settings { get; }

        public AdminApiServer Server { get; }

        public Uri BaseAddress { get; }

        public HttpClient Http { get; }

        public void Dispose()
        {
            Http.Dispose();
            Server.Dispose();
        }

        /// <summary>The <c>error</c> and <c>message</c> of an <see cref="ApiError"/> body; fails if the body has other fields.</summary>
        public static async Task<(string Error, string Message)> ReadError(HttpResponseMessage response)
        {
            using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            string[] names = body.RootElement.EnumerateObject().Select(p => p.Name).ToArray();
            if (!names.SequenceEqual(new[] { "error", "message" }))
                throw new InvalidOperationException("The error body has the fields " + String.Join(", ", names) + ".");
            return (body.RootElement.GetProperty("error").GetString(), body.RootElement.GetProperty("message").GetString());
        }
    }
}
