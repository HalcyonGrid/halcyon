using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Halcyon.DevGrid
{
    /// <summary>A bind mount of a service: a host path made visible inside the container.</summary>
    internal sealed class Mount
    {
        public string Source;
        public string Target;
        public bool ReadOnly;
    }

    /// <summary>The parts of a Compose service the host run needs.</summary>
    internal sealed class ServiceDefinition
    {
        public string Name;
        public List<string> Entrypoint = new List<string>();
        public List<string> Command = new List<string>();
        public Dictionary<string, string> Environment = new Dictionary<string, string>(StringComparer.Ordinal);
        public List<Mount> Mounts = new List<Mount>();
    }

    /// <summary>Reads the output of `docker compose config --format json`, the one definition of the grid.</summary>
    internal static class ComposeModel
    {
        public static Dictionary<string, ServiceDefinition> Parse(string json)
        {
            Dictionary<string, ServiceDefinition> services = new Dictionary<string, ServiceDefinition>(StringComparer.Ordinal);

            using (JsonDocument document = JsonDocument.Parse(json))
            {
                foreach (JsonProperty property in document.RootElement.GetProperty("services").EnumerateObject())
                {
                    ServiceDefinition service = new ServiceDefinition { Name = property.Name };
                    JsonElement element = property.Value;

                    ReadStrings(element, "entrypoint", service.Entrypoint);
                    ReadStrings(element, "command", service.Command);

                    if (element.TryGetProperty("environment", out JsonElement environment) && environment.ValueKind == JsonValueKind.Object)
                    {
                        foreach (JsonProperty variable in environment.EnumerateObject())
                            service.Environment[variable.Name] = variable.Value.ValueKind == JsonValueKind.Null ? string.Empty : variable.Value.GetString();
                    }

                    if (element.TryGetProperty("volumes", out JsonElement volumes) && volumes.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement volume in volumes.EnumerateArray())
                        {
                            if (volume.TryGetProperty("type", out JsonElement type) && type.GetString() == "bind")
                            {
                                service.Mounts.Add(new Mount
                                {
                                    Source = volume.GetProperty("source").GetString(),
                                    Target = volume.GetProperty("target").GetString(),
                                    ReadOnly = volume.TryGetProperty("read_only", out JsonElement readOnly) && readOnly.ValueKind == JsonValueKind.True,
                                });
                            }
                        }
                    }

                    services[service.Name] = service;
                }
            }

            return services;
        }

        private static void ReadStrings(JsonElement element, string name, List<string> into)
        {
            if (element.TryGetProperty(name, out JsonElement array) && array.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in array.EnumerateArray())
                    into.Add(item.GetString());
            }
        }
    }
}
