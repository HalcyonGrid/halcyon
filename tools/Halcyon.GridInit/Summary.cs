using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Halcyon.GridInit
{
    /// <summary>
    /// What grid init prints at the end: the steps, the files by outcome, the secrets <b>by name</b> (never a value) and the exact commands to go on with. A run never prints a secret, not even one it
    /// generated: they are in files of mode 0600 and the summary says which.
    /// </summary>
    public static class Summary
    {
        public static void Write(TextWriter output, GridAnswers a, GridInitReport report, SecretSet secrets)
        {
            output.WriteLine(report.DryRun ? "grid init (dry run: nothing was changed, no database was contacted)" : "grid init: done");
            output.WriteLine();

            output.WriteLine("Steps");
            foreach (StepResult step in report.Steps)
            {
                output.WriteLine("  " + Label(step.Outcome).PadRight(8) + step.Step + (string.IsNullOrEmpty(step.Detail) ? string.Empty : " (" + step.Detail + ")"));
                foreach (string line in step.Lines)
                    output.WriteLine("      " + line);
            }
            output.WriteLine();

            output.WriteLine("Files, under " + a.OutputDirectory);
            foreach (FileResult file in report.Files)
                output.WriteLine("  " + Label(file.Outcome).PadRight(10) + file.Path + (file.Backup != null ? " (the old one is " + file.Backup + ")" : string.Empty) + (file.Note != null ? " (" + file.Note + ")" : string.Empty));
            output.WriteLine();

            output.WriteLine("Secrets, by name (a value is never printed; each is in secrets/secrets.env and in the secret file of each process that needs it, mode 0600)");
            WriteNames(output, "new", secrets.Generated, report.DryRun ? "would be generated" : "generated now");
            WriteNames(output, "supplied", secrets.Supplied, report.DryRun ? "would be stored" : "stored now");
            WriteNames(output, "kept", secrets.Kept, "already in the file: never rewritten");
            output.WriteLine("  secret files: " + string.Join(", ", report.Files.Where(f => f.Secret).Select(f => f.Path)));
            output.WriteLine("  not stored anywhere: the database administrator's credential, and the first administrator's password (only its hash is in the database)");
            output.WriteLine();

            if (report.Warnings.Count > 0)
            {
                output.WriteLine("Warnings");
                foreach (string warning in report.Warnings)
                    output.WriteLine("  " + warning);
                output.WriteLine();
            }

            if (a.EmitCompose)
                output.WriteLine("Images: " + a.ImageRegistry + "/halcyon-*:" + a.ImageTag + " (the tag in " + ShellQuote(a.OutputDirectory) + "/.env; `docker compose config --resolve-image-digests` shows the digests it resolves to)");
            output.WriteLine("Next steps");
            foreach (string line in NextSteps(a, report))
                output.WriteLine("  " + line);
        }

        private static string Label(StepOutcome o) => o switch
        {
            StepOutcome.Done => "done",
            StepOutcome.Kept => "kept",
            StepOutcome.Would => "would",
            _ => "WARNING",
        };

        private static string Label(FileOutcome o) => o switch
        {
            FileOutcome.Created => "created",
            FileOutcome.Unchanged => "unchanged",
            FileOutcome.Kept => "KEPT",
            FileOutcome.Replaced => "replaced",
            FileOutcome.Merged => "MERGED",
            FileOutcome.WouldCreate => "would write",
            _ => "exists",
        };

        private static void WriteNames(TextWriter output, string label, IReadOnlyCollection<string> names, string meaning)
        {
            if (names.Count > 0)
                output.WriteLine("  " + label.PadRight(9) + string.Join(", ", names) + " (" + meaning + ")");
        }

        /// <summary>A word for a POSIX shell: as it is when it is made of plain characters, else in single quotes (an embedded single quote as '\'').</summary>
        public static string ShellQuote(string text)
        {
            if (text.Length > 0 && text.All(c => char.IsAsciiLetterOrDigit(c) || "._/-@:=+,".IndexOf(c) >= 0))
                return text;
            return "'" + text.Replace("'", "'\\''") + "'";
        }

        /// <summary>The commands that go on from here, exact (they name files and ports, never a secret).</summary>
        public static IReadOnlyList<string> NextSteps(GridAnswers a, GridInitReport report)
        {
            List<string> lines = new List<string>();
            string dir = ShellQuote(a.OutputDirectory);
            string name = a.AdminFirstName + " " + a.AdminLastName;
            string quotedName = ShellQuote(name);
            string api = "http://127.0.0.1:" + GridPorts.AdminApi.ToString(CultureInfo.InvariantCulture);
            int n = 1;

            if (a.EmitCompose)
            {
                lines.Add((n++).ToString(CultureInfo.InvariantCulture) + ". Start the grid (the database and the WHIP server must be reachable; Docker pulls " + a.ImageRegistry + "/halcyon-*:" + a.ImageTag + "):");
                lines.Add("     cd " + dir + " && docker compose up --detach --wait");
                lines.Add("   It returns when every process is healthy. The ports it publishes, and whether they are open to the network, are in " + dir + "/.env (HALCYON_BIND).");
            }
            if (a.EmitSystemd)
            {
                lines.Add((n++).ToString(CultureInfo.InvariantCulture) + ". Install and start the units (the release archive unpacked in " + a.InstallDirectory + ", the account " + a.ServiceUser + " existing and able to read " + dir + "/config and write " + dir + "/data):");
                lines.Add("     sudo install -d -o " + a.ServiceUser + " " + string.Join(" ", report.Plan.Services.Select(x => dir + "/data/" + x.Name)));
                lines.Add("     sudo cp " + dir + "/systemd/*.service " + dir + "/systemd/halcyon.target /etc/systemd/system/ && sudo systemctl daemon-reload && sudo systemctl start halcyon.target");
                lines.Add("   Each unit restarts a process on the restart command and on a crash, and leaves it stopped after `systemctl stop` and the shutdown command (docs/setting-up-a-grid.md).");
            }
            if (!a.EmitCompose && !a.EmitSystemd)
            {
                lines.Add((n++).ToString(CultureInfo.InvariantCulture) + ". Start each process with its own configuration directory and secret file, for example the user server:");
                lines.Add("     (set -a; . " + dir + "/secrets/userserver.env; set +a; HALCYON_CONFIG_DIR=" + dir + "/config/userserver HALCYON__ADMINAPI__ENABLED=true Halcyon.UserServer -background=true)");
                lines.Add("   in the order user server, grid server, messaging server, Aperture, inventory service, then the regions; or run grid init again with --emit compose or --emit systemd.");
            }

            lines.Add((n++).ToString(CultureInfo.InvariantCulture) + ". Log in to the admin API as the first administrator (it asks for the password):");
            lines.Add("     halcyon-admin --url " + api + " login --name " + quotedName + " --token-out " + dir + "/admin.token");
            lines.Add("     halcyon-admin --url " + api + " --token-file " + dir + "/admin.token token whoami");
            if (a.Tls != TlsKind.None)
            {
                lines.Add((n++).ToString(CultureInfo.InvariantCulture) + ". The proxy tier (--tls " + (a.Tls == TlsKind.Caddy ? "caddy" : "external") + ", docs/containers.md): two DNS records, " + a.PublicAddress + " (the login, Aperture, the inventory service and the grid pages) and "
                    + a.RegionAddress + " (the regions), both at the address of the machine that runs the proxy; and open 443 (TCP) to the internet" + (a.Tls == TlsKind.Caddy ? " so that the ACME authority can validate them" : string.Empty)
                    + ", and the regions' UDP ports (" + string.Join(", ", Enumerable.Range(0, a.RegionCount).Select(i => a.RegionPort(i).ToString(CultureInfo.InvariantCulture))) + ", UDP) at " + a.RegionIp + ". UDP is not covered by TLS.");
                lines.Add("   The routing table is " + dir + "/config/proxy/Caddyfile" + (a.Tls == TlsKind.External ? " (every proxy instance of yours carries the same one; an ingress or a balancer is written to the same host and prefix shape)" : " (generated: run grid init again when a region process is added)") + ".");
            }
            lines.Add((n++).ToString(CultureInfo.InvariantCulture) + ". Log in with a viewer at " + GridPlanner.LoginUrl(a) + "/ as " + name + " (the regions are in the files under " + dir + "/config/region-*).");
            lines.Add((n++).ToString(CultureInfo.InvariantCulture) + ". Optional, to move the regions' definitions from their files into the API (`region_info_source = \"adminapi\"`); each region needs the user server running first, which is why grid init does not do this:");
            for (int i = 0; i < a.RegionCount; i++)
            {
                lines.Add("     halcyon-admin --url " + api + " --token-file " + dir + "/admin.token region create --name " + ShellQuote(a.RegionName(i)) + " --location-x "
                    + (a.RegionLocationX + i).ToString(CultureInfo.InvariantCulture) + " --location-y " + a.RegionLocationY.ToString(CultureInfo.InvariantCulture)
                    + " --internal-port " + a.RegionPort(i).ToString(CultureInfo.InvariantCulture) + " --external-host " + GridPlanner.RegionHost(a) + (a.Tls != TlsKind.None ? " --outside-ip " + a.RegionIp : string.Empty) + " --owner-id " + (report.AdminId?.ToString() ?? "<the administrator's id>"));
                lines.Add("     halcyon-admin --url " + api + " --token-file " + dir + "/admin.token region token <the id region create printed> --token-out " + dir + "/region-" + a.RegionPort(i).ToString(CultureInfo.InvariantCulture) + ".token");
            }

            if (a.ImBridge)
            {
                lines.Add((n++).ToString(CultureInfo.InvariantCulture) + ". Configure your XMPP server (grid init does not run one): an external component for the domain avatars." + a.XmppDomain + " (or the bridge's xmpp_component_domain) on its port, with the secret XMPP_COMPONENT_SECRET from " + dir + "/secrets/secrets.env (docs/in-world-messaging.md).");
            }
            return lines;
        }
    }
}
