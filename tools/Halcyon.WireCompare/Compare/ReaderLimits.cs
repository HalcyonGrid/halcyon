namespace Halcyon.WireCompare.Compare
{
    /// <summary>
    /// The limits the comparer's reader enforces on one signature, from <see cref="Thresholds"/>. A test gives smaller ones, so that the check of each limit is shown with a small input instead of a gigabyte;
    /// the tool itself always reads with <see cref="Default"/>.
    /// </summary>
    internal sealed class ReaderLimits
    {
        public static ReaderLimits Default { get; } = new ReaderLimits();

        public int MaxRecords { get; init; } = Thresholds.MaxRecords;

        public int MaxLineChars { get; init; } = Thresholds.MaxLineChars;

        public long MaxBytes { get; init; } = Thresholds.MaxBytes;

        public int MaxPhases { get; init; } = Thresholds.MaxPhases;

        public int MaxShapeKeys { get; init; } = Thresholds.MaxShapeKeys;
    }
}
