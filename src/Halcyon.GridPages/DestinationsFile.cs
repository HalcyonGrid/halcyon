using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Halcyon.GridPages
{
    /// <summary>One entry of <c>destinations.json</c>: a title, the region to teleport to, where in it, and a line of text.</summary>
    internal sealed record Destination(string Name, string Region, int X, int Y, int Z, string Description);

    /// <summary>
    /// <c>destinations.json</c> (brief 39 decision 4): <c>[{"name": "...", "region": "...", "x": 128, "y": 128, "z": 25, "description": "..."}]</c>, at most
    /// <see cref="MaximumEntries"/> entries. Strict: a file that is not exactly that is refused as a whole (the page then falls back to the registered regions) rather
    /// than half shown. Every field is a string or a number, and is escaped where it is printed.
    /// </summary>
    internal static class DestinationsFile
    {
        public const int MaximumEntries = 200;

        /// <summary>The most registered regions the default list shows.</summary>
        public const int MaximumDefaultRegions = 100;

        private const int MaximumName = 100;
        private const int MaximumRegion = 64;
        private const int MaximumDescription = 500;
        private const double MaximumCoordinate = 100000;

        /// <summary>Reads the file's bytes; <c>null</c> and <paramref name="problem"/> (a sentence naming nothing of the content) when it is not valid.</summary>
        public static IReadOnlyList<Destination> Parse(byte[] json, out string problem)
        {
            problem = null;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 }))
                {
                    JsonElement root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Array)
                    {
                        problem = "is not a list of destinations";
                        return null;
                    }

                    if (root.GetArrayLength() > MaximumEntries)
                    {
                        problem = "has more than " + MaximumEntries + " destinations";
                        return null;
                    }

                    List<Destination> destinations = new List<Destination>();
                    foreach (JsonElement entry in root.EnumerateArray())
                    {
                        Destination destination = ReadEntry(entry, destinations.Count + 1, out problem);
                        if (destination == null)
                            return null;
                        destinations.Add(destination);
                    }

                    return destinations;
                }
            }
            catch (JsonException)
            {
                problem = "is not valid JSON";
                return null;
            }
        }

        private static Destination ReadEntry(JsonElement entry, int number, out string problem)
        {
            problem = null;
            if (entry.ValueKind != JsonValueKind.Object)
            {
                problem = "entry " + number + " is not an object";
                return null;
            }

            string name = null;
            string region = null;
            string description = String.Empty;
            double x = 128;
            double y = 128;
            double z = 25;

            foreach (JsonProperty property in entry.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String && property.Value.ValueKind != JsonValueKind.Number)
                {
                    problem = "entry " + number + " has a field that is not a string or a number";
                    return null;
                }

                switch (property.Name)
                {
                    case "name":
                        name = StringField(property.Value);
                        break;
                    case "region":
                        region = StringField(property.Value);
                        break;
                    case "description":
                        description = StringField(property.Value);
                        break;
                    case "x":
                        if (!Coordinate(property.Value, out x)) { problem = "entry " + number + " has an x that is not a number from 0 up"; return null; }
                        break;
                    case "y":
                        if (!Coordinate(property.Value, out y)) { problem = "entry " + number + " has a y that is not a number from 0 up"; return null; }
                        break;
                    case "z":
                        if (!Coordinate(property.Value, out z)) { problem = "entry " + number + " has a z that is not a number from 0 up"; return null; }
                        break;
                }
            }

            if (String.IsNullOrWhiteSpace(name) || name.Length > MaximumName)
            {
                problem = "entry " + number + " has no name, or one longer than " + MaximumName + " characters";
                return null;
            }

            if (String.IsNullOrWhiteSpace(region) || region.Length > MaximumRegion)
            {
                problem = "entry " + number + " has no region, or one longer than " + MaximumRegion + " characters";
                return null;
            }

            if (description == null || description.Length > MaximumDescription)
            {
                problem = "entry " + number + " has a description that is not text or is longer than " + MaximumDescription + " characters";
                return null;
            }

            return new Destination(name.Trim(), region.Trim(), (int)Math.Floor(x), (int)Math.Floor(y), (int)Math.Floor(z), description.Trim());
        }

        private static string StringField(JsonElement value)
        {
            return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }

        private static bool Coordinate(JsonElement value, out double number)
        {
            number = 0;
            return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out number) && number >= 0 && number <= MaximumCoordinate;
        }

        /// <summary>
        /// A teleport link: <c>secondlife://Region%20Name/x/y/z</c>. The name is percent-encoded, so it cannot end the attribute it sits in or add a path segment.
        /// </summary>
        public static string TeleportLink(string region, int x, int y, int z)
        {
            return "secondlife://" + Uri.EscapeDataString(region) + "/" + x.ToString(CultureInfo.InvariantCulture) + "/" + y.ToString(CultureInfo.InvariantCulture)
                + "/" + z.ToString(CultureInfo.InvariantCulture);
        }
    }
}
