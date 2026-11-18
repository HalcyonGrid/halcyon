using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Halcyon.GridInit
{
    /// <summary>
    /// <c>--emit systemd</c>: one unit per process of the grid and a <c>halcyon.target</c> that wants them all, written to <c>systemd/</c> (not installed, not enabled: copying them is the operator's step, and
    /// grid init prints the command). A unit names its configuration directory (<c>HALCYON_CONFIG_DIR</c>), its data directory (<c>HALCYON_DATA_DIR</c>, AGENTS.md rule 11), its secret file
    /// (<c>EnvironmentFile=</c>, read by systemd as root, so the account the process runs as needs no right to the secrets directory) and the executable in the release archive.
    ///
    /// <para><b>Exit codes</b> (the owner's decision of 2026-11-16, <c>docs/containers.md</c> "Signals, shutdown and grace periods", <c>docs/service-host.md</c> "Exit codes"): a process exits 0 on SIGTERM
    /// (<c>systemctl stop</c>), 63 on the restart command and 64 on the shutdown command. So every unit has <c>Restart=on-failure</c> (63 and every crash come back: a non-zero exit, a signal, a timeout),
    /// <c>SuccessExitStatus=64</c> (the shutdown command is a clean stop: not restarted, not "failed"), <c>RestartSec=10</c> with a backoff and <c>TimeoutStopSec</c> equal to the grace period the Compose test grid uses
    /// (60 for a region, which persists its objects, 30 for the others).</para>
    ///
    /// <para><b><c>RestartPreventExitStatus=1</c> is not used, for any unit, and that is a departure from the brief</b>, which asked for it only where every process exits 1 for start-up problems alone.
    /// That does not hold: the four older servers' <c>Main</c> sets the exit code to 1 "under any circumstance other than an explicit exit" (a fault while running ends there) and
    /// <c>BaseHalcyonServer.Shutdown</c> exits 1 when the specific shutdown throws; the service host exits 1 for "a stop that fails" as well as for start-up problems (<c>docs/service-host.md</c>);
    /// the simulator's <c>Environment.Exit(1)</c> calls are start-up problems only (a bad configuration, a failed registration), but a unit with a different rule for one process helps no one.
    /// Instead <c>StartLimitBurst</c> stops a start-up problem that repeats: after 20 starts in 10 minutes (about 100 seconds of failing, which also covers the order the processes wait for each other in) the
    /// unit stays failed, with the log saying why.</para>
    /// </summary>
    public static class SystemdRenderer
    {
        public static IEnumerable<PlannedFile> Render(GridPlan plan)
        {
            GridAnswers a = plan.Answers;
            string output = Path.GetFullPath(a.OutputDirectory);
            foreach (ServiceSpec service in plan.Services)
                yield return new PlannedFile { Path = "systemd/" + UnitName(service), Description = "the systemd unit of " + service.Title, Content = Unit(a, plan, service, output) };

            StringBuilder target = new StringBuilder();
            target.Append("# Written by halcyon-admin grid init: the whole grid \"").Append(Safe(a.GridNick)).Append("\". `systemctl start halcyon.target` starts every process; `systemctl stop halcyon.target` stops them.\n");
            target.Append("[Unit]\nDescription=Halcyon grid ").Append(Safe(a.GridNick)).Append('\n');
            target.Append("Wants=").Append(string.Join(" ", plan.Services.Select(UnitName))).Append('\n');
            target.Append("After=network-online.target\nWants=network-online.target\n\n[Install]\nWantedBy=multi-user.target\n");
            yield return new PlannedFile { Path = "systemd/halcyon.target", Description = "the target that starts the whole grid", Content = target.ToString() };
        }

        public static string UnitName(ServiceSpec service) => "halcyon-" + service.Name + ".service";

        private static string Safe(string text) => new string(text.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').ToArray());

        /// <summary>A value for an <c>Environment=</c> line: systemd expands % specifiers in it, so a percent sign is doubled, and the assignment is quoted.</summary>
        /// <summary>A percent sign in a unit is a specifier: doubled, it is a percent sign.</summary>
        private static string Specifiers(string text) => text.Replace("%", "%%");

        /// <summary>
        /// A word of ExecStart=: systemd expands specifiers (<c>%</c>) and environment references (<c>$</c>) in it and splits it at spaces. Paths and arguments here are validated to be plain, and a word is still
        /// written so that they could not be read otherwise: <c>%</c> and <c>$</c> doubled, and double quotes around a word with a space or a quote.
        /// </summary>
        internal static string ExecWord(string text)
        {
            string escaped = text.Replace("%", "%%").Replace("$", "$$");
            if (escaped.IndexOfAny(new[] { ' ', '\t', '"', '\'', '\\' }) < 0)
                return escaped;
            return "\"" + escaped.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        private static string Assignment(string key, string value)
        {
            string escaped = value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("%", "%%");
            return "Environment=\"" + key + "=" + escaped + "\"";
        }

        private static string Unit(GridAnswers a, GridPlan plan, ServiceSpec service, string output)
        {
            string install = a.InstallDirectory.TrimEnd('/');
            string config = service.ConfigDirectory == null ? null : output + "/" + service.ConfigDirectory;
            StringBuilder u = new StringBuilder();
            u.Append("# Written by halcyon-admin grid init for ").Append(service.Title).Append(" of the grid \"").Append(Safe(a.GridNick)).Append("\". Not installed, not enabled.\n");
            u.Append("# Exit codes: 0 after SIGTERM, 63 the restart command, 64 the shutdown command (restarted: 63 and crashes; stopped: 0 and 64). RestartPreventExitStatus=1 is not used: docs/setting-up-a-grid.md says why.\n");
            u.Append("[Unit]\n");
            u.Append("Description=Halcyon ").Append(service.Title).Append(" (").Append(Safe(a.GridNick)).Append(")\n");
            u.Append("PartOf=halcyon.target\n");
            u.Append("After=network-online.target");
            foreach (string after in service.After.Where(x => plan.Services.Any(s => s.Name == x)))
                u.Append(" halcyon-").Append(after).Append(".service");
            u.Append("\nWants=network-online.target\n");
            // 20 starts in 10 minutes: long enough for the processes that wait for each other, short enough that a start-up problem that repeats ends in "failed".
            u.Append("StartLimitIntervalSec=600\nStartLimitBurst=20\n\n");

            u.Append("[Service]\n");
            u.Append("Type=simple\n");
            u.Append("User=").Append(a.ServiceUser).Append('\n');
            u.Append("WorkingDirectory=").Append(install).Append('\n');
            if (config != null)
                u.Append(Assignment("HALCYON_CONFIG_DIR", config)).Append('\n');
            u.Append(Assignment("HALCYON_DATA_DIR", output + "/data/" + service.Name)).Append('\n');
            foreach (KeyValuePair<string, string> pair in service.Env.Concat(service.SystemdEnv))
                u.Append(Assignment(pair.Key, pair.Value)).Append('\n');
            if (service.Name == "aperture")
                u.Append(Assignment("HALCYON__ASSETSREAD__CACHEPATH", output + "/data/aperture/cache")).Append('\n');
            if (service.SecretFile != null)
                u.Append("EnvironmentFile=").Append(Specifiers(output + "/" + service.SecretFile)).Append('\n');

            u.Append("ExecStart=").Append(ExecWord(install + "/" + service.Executable));
            foreach (string argument in service.Arguments)
                u.Append(' ').Append(ExecWord(argument.Replace("{config}", config ?? string.Empty).Replace("{install}", install)));
            u.Append('\n');

            u.Append("Restart=on-failure\n");
            u.Append("SuccessExitStatus=64\n");
            // A backoff: 10 s, growing in 5 steps to 300 s (systemd 254 and later; an older systemd ignores RestartSteps and RestartMaxDelaySec with a warning and restarts every 10 s).
            u.Append("RestartSec=10\nRestartSteps=5\nRestartMaxDelaySec=300\n");
            u.Append("TimeoutStopSec=").Append(service.GraceSeconds.ToString(CultureInfo.InvariantCulture)).Append('\n');
            // What the process may touch: the release archive and the configuration are read-only, its own data directory is the only place it writes, no capability, no device, no home,
            // no kernel setting, no new namespace, only the address families a grid uses. Not MemoryDenyWriteExecute: the .NET JIT needs a mapping that is writable and then executable.
            u.Append("NoNewPrivileges=true\nPrivateTmp=true\nProtectSystem=strict\n");
            u.Append("ReadWritePaths=").Append(Specifiers(output)).Append("/data/").Append(service.Name).Append('\n');
            u.Append("ProtectHome=true\nPrivateDevices=true\nProtectKernelTunables=true\nProtectKernelModules=true\nProtectControlGroups=true\n");
            u.Append("RestrictSUIDSGID=true\nRestrictNamespaces=true\nLockPersonality=true\nCapabilityBoundingSet=\nAmbientCapabilities=\n");
            u.Append("RestrictAddressFamilies=AF_INET AF_INET6 AF_UNIX\nUMask=0077\n\n");

            u.Append("[Install]\nWantedBy=halcyon.target\n");
            return u.ToString();
        }
    }
}
