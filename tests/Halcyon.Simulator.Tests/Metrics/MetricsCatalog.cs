// Compiled into several test projects (the guard and each per-instrument test project), some with nullable annotations on.
#nullable disable

using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Halcyon.Simulator.Tests.Metrics
{
    /// <summary>One row of the catalog in docs/metrics.md.</summary>
    public sealed class CatalogRow
    {
        public string Meter;
        public string Instrument;
        public string Kind;
        public string Unit;
        public HashSet<string> AttributeKeys = new HashSet<string>(StringComparer.Ordinal);

        public override string ToString()
        {
            return Meter + " / " + Instrument;
        }
    }

    /// <summary>What an instrument of a metrics class says about itself.</summary>
    public sealed class InstrumentInfo
    {
        public string Meter;
        public string Instrument;
        public string Kind;
        public string Unit;
        public string Class;
    }

    /// <summary>
    /// Reads docs/metrics.md and the metrics classes, and says where they differ (ADR 0038 point 4: the catalog is a contract with
    /// operators). The catalog is the first table between <c>&lt;!-- metrics-catalog --&gt;</c> and <c>&lt;!-- /metrics-catalog --&gt;</c>:
    /// <c>| Meter | Instrument | Kind | Unit | Attributes | Emitted by | Meaning |</c>. The Attributes cell is <c>-</c> or entries separated by
    /// <c>;</c>, each beginning with the attribute's key in backticks, then its allowed values. The built-in meters are the first
    /// column of the table between <c>&lt;!-- builtin-meters --&gt;</c> and <c>&lt;!-- /builtin-meters --&gt;</c>.
    /// </summary>
    public static class MetricsCatalog
    {
        public static readonly string[] Kinds =
        {
            "counter", "histogram", "updowncounter", "gauge", "observable counter", "observable gauge", "observable updowncounter",
        };

        private static readonly Regex Backticked = new Regex("`([^`]+)`", RegexOptions.Compiled);

        public static string RepositoryRoot()
        {
            string directory = AppContext.BaseDirectory;
            while (directory != null && !File.Exists(Path.Combine(directory, "Halcyon.slnx")))
                directory = Path.GetDirectoryName(directory);
            if (directory == null)
                throw new InvalidOperationException("Halcyon.slnx was not found above " + AppContext.BaseDirectory);
            return directory;
        }

        public static string ReadDocument()
        {
            return File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "metrics.md"));
        }

        private static IEnumerable<string[]> Rows(string markdown, string marker)
        {
            string start = "<!-- " + marker + " -->";
            string end = "<!-- /" + marker + " -->";
            int from = markdown.IndexOf(start, StringComparison.Ordinal);
            int to = markdown.IndexOf(end, StringComparison.Ordinal);
            if (from < 0 || to < from)
                throw new InvalidOperationException("docs/metrics.md has no " + start + " ... " + end + " block.");

            string[] lines = markdown.Substring(from + start.Length, to - from - start.Length).Split('\n');
            // The header and the separator row are the first two table lines.
            IEnumerable<string> table = lines.Select(l => l.Trim()).Where(l => l.StartsWith("|", StringComparison.Ordinal)).Skip(2);
            foreach (string line in table)
                yield return SplitRow(line);
        }

        /// <summary>Splits a table row on <c>|</c> outside backticks (an attribute value may be <c>a|b</c> written as <c>\|</c>).</summary>
        private static string[] SplitRow(string line)
        {
            string inner = line.Trim().Trim('|');
            return Regex.Split(inner, @"(?<!\\)\|").Select(c => c.Trim().Replace("\\|", "|")).ToArray();
        }

        public static List<CatalogRow> ParseCatalog(string markdown)
        {
            List<CatalogRow> rows = new List<CatalogRow>();
            foreach (string[] cells in Rows(markdown, "metrics-catalog"))
            {
                if (cells.Length < 7)
                    throw new InvalidOperationException("A catalog row has " + cells.Length + " cells, not 7: " + String.Join(" | ", cells));

                CatalogRow row = new CatalogRow
                {
                    Meter = Unquote(cells[0]),
                    Instrument = Unquote(cells[1]),
                    Kind = cells[2].Trim().ToLowerInvariant(),
                    Unit = Unquote(cells[3]),
                };

                if (cells[4].Trim() != "-")
                {
                    foreach (string entry in cells[4].Split(';'))
                    {
                        Match key = Backticked.Match(entry);
                        if (!key.Success)
                            throw new InvalidOperationException("An attribute entry has no key in backticks (" + row + "): " + entry);
                        row.AttributeKeys.Add(key.Groups[1].Value);
                    }
                }

                rows.Add(row);
            }

            return rows;
        }

        public static List<string> ParseBuiltInMeters(string markdown)
        {
            return Rows(markdown, "builtin-meters").Select(cells => Unquote(cells[0])).ToList();
        }

        private static string Unquote(string cell)
        {
            Match match = Backticked.Match(cell);
            return match.Success ? match.Groups[1].Value : cell.Trim();
        }

        /// <summary>The kind of an instrument, in the words of the catalog.</summary>
        public static string KindOf(Instrument instrument)
        {
            string name = instrument.GetType().Name;
            name = name.Substring(0, name.IndexOf('`') < 0 ? name.Length : name.IndexOf('`'));
            switch (name)
            {
                case "Counter": return "counter";
                case "Histogram": return "histogram";
                case "UpDownCounter": return "updowncounter";
                case "Gauge": return "gauge";
                case "ObservableCounter": return "observable counter";
                case "ObservableGauge": return "observable gauge";
                case "ObservableUpDownCounter": return "observable updowncounter";
                default: throw new InvalidOperationException("Unknown instrument type " + instrument.GetType());
            }
        }

        /// <summary>
        /// The instruments held in the static fields of a metrics class (ADR 0038 point 1: one class per meter, its instruments as static
        /// fields, and a <c>public const string MeterName</c>).
        /// </summary>
        public static List<InstrumentInfo> InstrumentsOf(Type metricsClass)
        {
            // Touching a static field runs the class's initializer, which creates the meter.
            List<InstrumentInfo> found = new List<InstrumentInfo>();
            foreach (FieldInfo field in metricsClass.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            {
                Instrument instrument = field.GetValue(null) as Instrument;
                if (instrument == null)
                    continue;

                found.Add(new InstrumentInfo
                {
                    Meter = instrument.Meter.Name,
                    Instrument = instrument.Name,
                    Kind = KindOf(instrument),
                    Unit = instrument.Unit ?? String.Empty,
                    Class = metricsClass.Name,
                });
            }

            return found;
        }

        public static string MeterNameOf(Type metricsClass)
        {
            FieldInfo field = metricsClass.GetField("MeterName", BindingFlags.Public | BindingFlags.Static);
            if (field == null || !field.IsLiteral || field.FieldType != typeof(string))
                throw new InvalidOperationException(metricsClass.Name + " has no public const string MeterName.");
            return (string)field.GetRawConstantValue();
        }

        /// <summary>Every way the instruments and the catalog disagree, as sentences. Empty when they agree.</summary>
        public static List<string> Differences(IEnumerable<InstrumentInfo> instruments, IEnumerable<CatalogRow> catalog)
        {
            List<string> differences = new List<string>();
            List<InstrumentInfo> actual = instruments.ToList();
            List<CatalogRow> rows = catalog.ToList();

            foreach (IGrouping<string, CatalogRow> duplicate in rows.GroupBy(r => r.Instrument).Where(g => g.Count() > 1))
                differences.Add("The catalog lists " + duplicate.Key + " " + duplicate.Count() + " times.");
            foreach (IGrouping<string, InstrumentInfo> duplicate in actual.GroupBy(i => i.Instrument).Where(g => g.Count() > 1))
                differences.Add("The instrument name " + duplicate.Key + " is used " + duplicate.Count() + " times in the code.");

            foreach (InstrumentInfo instrument in actual)
            {
                CatalogRow row = rows.FirstOrDefault(r => r.Instrument == instrument.Instrument);
                if (row == null)
                {
                    differences.Add(instrument.Class + " has the instrument " + instrument.Instrument + ", which the catalog does not list.");
                    continue;
                }

                if (row.Meter != instrument.Meter)
                    differences.Add(instrument.Instrument + " is in meter " + instrument.Meter + " in the code and " + row.Meter + " in the catalog.");
                if (row.Kind != instrument.Kind)
                    differences.Add(instrument.Instrument + " is a " + instrument.Kind + " in the code and a " + row.Kind + " in the catalog.");
                if (row.Unit != instrument.Unit)
                    differences.Add(instrument.Instrument + " has the unit '" + instrument.Unit + "' in the code and '" + row.Unit + "' in the catalog.");
            }

            foreach (CatalogRow row in rows)
            {
                if (!actual.Any(i => i.Instrument == row.Instrument))
                    differences.Add("The catalog lists " + row.Instrument + ", which no metrics class has.");
                if (!Kinds.Contains(row.Kind))
                    differences.Add("The catalog gives " + row.Instrument + " the kind '" + row.Kind + "', which is not one of: " + String.Join(", ", Kinds) + ".");
            }

            return differences;
        }

        /// <summary>The attribute keys a recorded sample carried that the catalog does not list for the instrument.</summary>
        public static List<string> UnlistedAttributeKeys(IEnumerable<CatalogRow> catalog, string instrument, IEnumerable<string> recordedKeys)
        {
            CatalogRow row = catalog.FirstOrDefault(r => r.Instrument == instrument);
            if (row == null)
                return new List<string> { "(" + instrument + " is not in the catalog)" };
            return recordedKeys.Distinct().Where(k => !row.AttributeKeys.Contains(k)).ToList();
        }
    }
}
