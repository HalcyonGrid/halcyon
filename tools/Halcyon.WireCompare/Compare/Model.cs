using System;
using System.Collections.Generic;

namespace Halcyon.WireCompare.Compare
{
    /// <summary>One line of the report that is not "same": what was compared, the two values as text, and the verdict. Everything in it is a number or a name of the closed vocabulary.</summary>
    internal sealed class Finding
    {
        public string Phase { get; set; }

        public string Section { get; init; }

        public string Subject { get; init; }

        public Verdict Verdict { get; init; }

        public string A { get; init; }

        public string B { get; init; }

        public string Note { get; init; } = string.Empty;
    }

    /// <summary>What one section found in one phase: its listed findings (never the ones that are the same), how many comparisons were the same, and lines of its own to print.</summary>
    internal sealed class SectionResult
    {
        public List<Finding> Findings { get; } = new List<Finding>();

        /// <summary>Comparisons that came out the same (not listed).</summary>
        public int Same { get; set; }

        /// <summary>Free lines for the report: a diff, a list of the largest corrections. Numbers and names of the closed vocabulary only.</summary>
        public List<string> Lines { get; } = new List<string>();

        /// <summary>Lines to print as they are in a code block: the order diff.</summary>
        public List<string> Block { get; } = new List<string>();

        /// <summary>The comparisons that were made, the same ones and the listed ones, not counting those that could not be made.</summary>
        public int Compared
        {
            get
            {
                int n = Same;
                foreach (Finding f in Findings)
                {
                    if (f.Verdict != Verdict.NotComparable)
                        n++;
                }

                return n;
            }
        }

        public void Add(Finding f)
        {
            Findings.Add(f);
        }

        /// <summary>The worst verdict of the listed findings; "same" when there are none but comparisons were made; "not comparable" when nothing could be compared.</summary>
        public Verdict Verdict
        {
            get
            {
                Verdict v = Verdict.NotComparable;
                foreach (Finding f in Findings)
                    v = VerdictText.Worse(v, f.Verdict);
                if (v == Verdict.NotComparable && Same > 0)
                    return Verdict.Same;
                if (v == Verdict.Tolerable || v == Verdict.Different)
                    return v;
                return Verdict.NotComparable;
            }
        }
    }

    /// <summary>Options of one comparison.</summary>
    internal sealed class ComparisonOptions
    {
        /// <summary>The scenario the owner means (<c>--scenario</c>): both signatures must say it. Null: they need only agree, or the report says they do not.</summary>
        public string Scenario { get; init; }

        /// <summary>Which message, block and field names may be printed. The names of LibreMetaverse's message classes only; only the test of the vocabulary's own mutant gives another.</summary>
        internal Vocabulary Vocabulary { get; init; } = Vocabulary.Default;

        /// <summary>The limits of the reader. Only the tests give others (a small input that reaches a limit); the tool reads with the defaults.</summary>
        internal ReaderLimits Limits { get; init; } = ReaderLimits.Default;
    }

    internal sealed class CompareResult
    {
        public Verdict Verdict { get; init; }

        /// <summary>The report (markdown, ASCII). Empty when the comparison was refused.</summary>
        public string Report { get; init; } = string.Empty;

        /// <summary>0 same or tolerable, 1 differences, 2 refused (a signature that cannot be read, another schema, nothing to compare).</summary>
        public int ExitCode { get; init; }

        /// <summary>Why a comparison was refused: a fixed sentence, never text from a file.</summary>
        public string Refusal { get; init; }

        /// <summary>Every finding that is not "same", across phases and sections, in report order.</summary>
        public IReadOnlyList<Finding> Findings { get; init; } = Array.Empty<Finding>();

        /// <summary>One line for the terminal: the verdict and the counts.</summary>
        public string Summary { get; init; } = string.Empty;

        /// <summary>The lines <c>this report is not safe to share: ...</c> of the report's header, one for each reason: a signature that is not share-safe, a time resolution finer than <see cref="Thresholds.ShareTimeResolutionMs"/>.</summary>
        public IReadOnlyList<string> ShareWarnings { get; init; } = Array.Empty<string>();

        /// <summary>Warnings the header of the report carries.</summary>
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    }
}
