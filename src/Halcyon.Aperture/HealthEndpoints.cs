using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Halcyon.Framework.Health;

namespace Halcyon.Aperture {
	/// <summary>
	/// /health/live, /health/startup and /health/ready: the same paths, status codes, content type and bodies as every
	/// other Halcyon process (<see cref="HealthResponse"/>, ADR 0028), unauthenticated, GET and HEAD.
	/// </summary>
	internal static class HealthEndpoints {
		public static void Map(IEndpointRouteBuilder app, HealthState health) {
			Map(app, HealthResponse.LivePath, HealthCheckKind.Live, health);
			Map(app, HealthResponse.StartupPath, HealthCheckKind.Startup, health);
			Map(app, HealthResponse.ReadyPath, HealthCheckKind.Ready, health);
		}

		private static void Map(IEndpointRouteBuilder app, string path, HealthCheckKind kind, HealthState health) {
			app.MapMethods(path, new[] { HttpMethods.Get, HttpMethods.Head }, async (HttpContext context) => {
				var healthy = health.Evaluate(kind);
				var body = HealthResponse.Body(healthy);

				context.Response.StatusCode = HealthResponse.StatusCode(healthy);
				context.Response.ContentType = HealthResponse.ContentType;
				context.Response.ContentLength = body.Length;

				if (!HttpMethods.IsHead(context.Request.Method)) {
					await context.Response.Body.WriteAsync(body);
				}
			});
		}
	}
}
