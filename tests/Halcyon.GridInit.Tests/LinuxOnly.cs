namespace Halcyon.GridInit.Tests
{
    /// <summary>Why a test skips on Windows (<c>[Platform(Exclude = "Win", Reason = ...)]</c>); the CI Windows job runs the unit suite.</summary>
    internal static class LinuxOnly
    {
        public const string GridInit = "grid init writes systemd units and a Compose project for a Linux machine, and takes only the absolute paths of one (--output is letters, digits and . _ - /), so a Windows temp path is refused by design.";
    }
}