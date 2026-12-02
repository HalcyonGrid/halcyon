using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Halcyon.Framework.Communications;

namespace Halcyon.GridInit
{
    /// <summary>What a run did, for the summary: it names files, steps and secrets, never a value.</summary>
    public sealed class GridInitReport
    {
        public List<StepResult> Steps { get; } = new List<StepResult>();

        public List<FileResult> Files { get; } = new List<FileResult>();

        public List<string> Warnings { get; } = new List<string>();

        public GridPlan Plan { get; set; }

        public Guid? AdminId { get; set; }

        public bool DryRun { get; set; }
    }

    public sealed class GridInitResult
    {
        /// <summary>0 done; 1 a step failed (the message says which; what was done before it is kept and a second run goes on from there); 2 the answers are wrong (nothing was done).</summary>
        public int ExitCode { get; init; }

        public GridInitReport Report { get; init; }
    }

    /// <summary>What the caller can offer: a way to ask for a secret at a terminal (null when there is none). A secret that is needed and not given is an error, not a default.</summary>
    public sealed class GridInitEnvironment
    {
        public TextWriter Out { get; init; }

        public TextWriter Error { get; init; }

        /// <summary>Asks for a secret without echo; null when there is no terminal. The argument is what is being asked for ("the database administrator's password").</summary>
        public Func<string, string> PromptSecret { get; init; }

        public SecretGenerator Generator { get; init; } = new SecretGenerator();

        /// <summary>
        /// The outfit the first administrator is dressed in (handoff brief 49): the same <see cref="Halcyon.Data.DefaultOutfit"/> the user server dresses every new account in. Null (the default) reads
        /// the process's environment the way the user server reads its settings (<c>HALCYON__LIBRARY__DEFAULT_OUTFIT</c>, <c>HALCYON__LIBRARY__LIBRARIESXMLFILE</c>, <c>HALCYON__LIBRARY__LIBRARYNAME</c>), with the
        /// library at <c>./inventory/Libraries.xml</c> or, failing that, beside the executable; an empty default outfit setting dresses no one.
        /// </summary>
        public Halcyon.Data.DefaultOutfit DefaultOutfit { get; init; }

        /// <summary>True when <see cref="DefaultOutfit"/> is the choice of the caller and not the environment's (a test that says "none" is not read as "ask the environment").</summary>
        public bool DefaultOutfitGiven { get; init; }
    }

    /// <summary>
    /// <c>halcyon-admin grid init</c> without a terminal: the order of ADR 0020 point 5. <b>Nothing is written until the run is known to be able to finish its first step</b>: the answers
    /// are checked, the output directory is probed, the database administrator's credential is tried and the limited account's state is looked at; only then do the secrets go to
    /// disk (before the database is touched, so that the limited account's password can never exist only in memory), then the database steps, then the files that need the first administrator's id.
    /// A run that stops part way leaves what it did, each piece idempotent, and says what to do; running it again continues.
    /// </summary>
    public static class GridInitRunner
    {
        public static GridInitResult Run(GridAnswers a, GridInitEnvironment env)
        {
            GridInitReport report = new GridInitReport { DryRun = a.DryRun };

            // 1. The answers, and the combinations that only make sense together.
            List<string> problems = new List<string>(a.Problems);
            problems.AddRange(GridPlanner.Check(a));
            if (problems.Count > 0)
                return Wrong(env, report, problems);

            // 2. The secrets: what is on disk, what was supplied, what is to be generated.
            string secretsPath = Path.Combine(Path.GetFullPath(a.OutputDirectory), "secrets", "secrets.env");
            Dictionary<string, string> stored = File.Exists(secretsPath) ? EnvFile.Parse(File.ReadAllText(secretsPath)) : new Dictionary<string, string>();
            if (!stored.ContainsKey(SecretNames.WhipPassword) && string.IsNullOrEmpty(a.Secrets.WhipPassword))
                a.Secrets.WhipPassword = Ask(env, "the asset server's (WHIP) password", a.DryRun);
            if (a.ImBridge && !stored.ContainsKey(SecretNames.XmppAdminPassword) && string.IsNullOrEmpty(a.Secrets.XmppAdminPassword))
                a.Secrets.XmppAdminPassword = Ask(env, "the XMPP administrator's password", a.DryRun);
            if (!GridAnswers.IsSafeSecret(a.Secrets.WhipPassword ?? "x") || !GridAnswers.IsSafeSecret(a.Secrets.XmppAdminPassword ?? "x"))
                problems.Add("A password that was asked for has a character that cannot be written to a configuration file safely (use letters, digits and - _ . ~ + / = : @ ! % ^ *, up to 128).");

            SecretSet secrets = SecretSet.Resolve(a, stored, env.Generator, problems);
            if (problems.Count > 0)
                return Wrong(env, report, problems);

            // 3. Can the files be written, and can the database be reached? Nothing has been changed yet.
            GridPlan sketch;
            try
            {
                sketch = GridPlanner.Plan(a, secrets, null);
            }
            catch (GridInitException e)
            {
                return Wrong(env, report, new[] { e.Message });
            }

            OutputWriter writer = new OutputWriter(a.OutputDirectory, a.Force, a.DryRun);
            List<string> blocks = writer.Preflight(sketch.Files).ToList();
            if (blocks.Count > 0)
                return Failed(env, report, blocks[0]);

            DatabaseSetup database = null;
            bool adminExists = false;
            if (!a.DryRun)
            {
                string adminPassword = a.Secrets.DatabaseAdminPassword ?? Ask(env, "the database administrator's password (" + a.DatabaseAdminUser + " on " + a.DatabaseHost + ")", false);
                if (string.IsNullOrEmpty(adminPassword))
                    return Failed(env, report, "The database administrator's password is required (HALCYON_INIT_DATABASE_ADMIN_PASSWORD, --database-admin-password-file, or a prompt at a terminal). Nothing was changed.");
                Halcyon.Data.DefaultOutfit outfit;
                try
                {
                    outfit = env.DefaultOutfitGiven ? env.DefaultOutfit : DatabaseSetup.OutfitFromEnvironment();
                }
                catch (InvalidOperationException e)
                {
                    return Failed(env, report, e.Message + " Nothing was changed.");
                }
                database = new DatabaseSetup(a, adminPassword, outfit);
                try
                {
                    IReadOnlyList<string> incomplete = database.IncompleteSchemas();
                    if (incomplete.Count > 0)
                        return Failed(env, report, incomplete[0] + " Nothing was changed.");
                    bool limitedExists = database.CheckConnectionAndLimitedAccount();
                    if (limitedExists && secrets.Generated.Contains(SecretNames.DatabasePassword))
                    {
                        return Failed(env, report, "The database account " + a.LimitedUser + "@" + a.LimitedUserHost + " already exists and its password is not in secrets/secrets.env of " + a.OutputDirectory
                            + ": a run never changes an account's password. Give its password (HALCYON_INIT_LIMITED_USER_PASSWORD or --limited-user-password-file), or drop the account and run again. Nothing was changed.");
                    }

                    // A grid that is already there: its keys are not ours to invent, and an account that exists is not ours to promote unasked.
                    if (!a.AllowExistingGrid && secrets.Generated.Contains(SecretNames.GridKey) && database.CountAccounts() > 0)
                        return Wrong(env, report, new[] { "The core schema " + a.CoreSchema + " already has accounts and " + a.OutputDirectory + " has no secrets: a grid key generated now would not match the running grid's. Run this in the directory that holds the grid's secrets, or give --allow-existing-grid." });
                    Guid? existingAdmin = database.FindAccount(a.AdminFirstName, a.AdminLastName);
                    adminExists = existingAdmin.HasValue;
                    if (adminExists && !a.PromoteExisting && !database.HoldsAdministratorTemplate(existingAdmin.Value))
                        return Wrong(env, report, new[] { "The account " + a.AdminFirstName + " " + a.AdminLastName + " exists and does not hold the administrator role template: giving it every administrator scope is a decision. Give --promote-existing to do it, or name another account." });
                    if (!adminExists && string.IsNullOrEmpty(a.Secrets.AdminPassword))
                        a.Secrets.AdminPassword = Ask(env, "the password for the new administrator " + a.AdminFirstName + " " + a.AdminLastName, false);
                    if (!adminExists && !AccountRules.IsValidPassword(a.Secrets.AdminPassword))
                        return Failed(env, report, "The first administrator's password is required, 8 to 128 characters with no control character (HALCYON_INIT_ADMIN_PASSWORD, --admin-password-file, or a prompt at a terminal). Nothing was changed.");
                }
                catch (GridInitException e)
                {
                    return Failed(env, report, e.Message + " Nothing was changed.");
                }
            }

            // 4. The secrets reach the disk before the database changes.
            try
            {
                report.Files.AddRange(writer.Write(sketch.Files.Where(f => f.Secret)));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return Failed(env, report, "Could not write the secret files: " + e.GetType().Name + ".");
            }

            // 5. The database.
            Guid? adminId = null;
            if (a.DryRun)
            {
                foreach (string step in DryRunSteps(a))
                    report.Steps.Add(new StepResult { Step = step, Outcome = StepOutcome.Would });
            }
            else
            {
                try
                {
                    string limitedPassword = secrets[SecretNames.DatabasePassword];
                    report.Steps.Add(database.EnsureSchema(a.CoreSchema, "core"));
                    report.Steps.Add(database.EnsureSchema(a.RdbSchema, "rdb"));
                    report.Steps.Add(database.EnsureLimitedAccount(limitedPassword));
                    report.Steps.AddRange(database.Upgrade());
                    report.Steps.AddRange(database.EnsureAdministrator(a.Secrets.AdminPassword, out Guid id));
                    adminId = id;
                    report.Steps.Add(database.VerifyLimitedAccount(limitedPassword, secrets.Supplied.Contains(SecretNames.DatabasePassword)));
                }
                catch (GridInitException e)
                {
                    return Failed(env, report, e.Message + " What was done before it is kept; run the same command again to go on.");
                }
            }

            // 6. Everything else, now that the first administrator's id is known.
            GridPlan plan = GridPlanner.Plan(a, secrets, adminId);
            report.Plan = plan;
            report.AdminId = adminId;
            try
            {
                report.Files.AddRange(writer.Write(plan.Files.Where(f => !f.Secret)));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return Failed(env, report, "Could not write the configuration files: " + e.GetType().Name + ". What was done before it is kept; run the same command again to go on.");
            }

            report.Warnings.Add("The limited database account is " + a.LimitedUser + "@" + a.LimitedUserHost + (a.LimitedUserHost == "%"
                ? ": any host that can reach the database server may connect as it with its password. Narrow it (--limited-user-host) to the address your grid's processes connect from where you can."
                : ": only that host may connect as it; a process of the grid on another machine cannot connect."));
            if (!writer.HasModes)
                report.Warnings.Add("This system does not keep file modes: the secret files could not be set to 0600. Keep " + a.OutputDirectory + " in a folder only you can read.");
            foreach (FileResult kept in report.Files.Where(f => f.Outcome == FileOutcome.Kept))
                report.Warnings.Add(kept.Path + " exists and differs from what this run would write: it was left as it is (--force replaces it and keeps the old one as " + kept.Path + ".bak; a file that an option you added since the first run changes needs --force to include it).");

            string bridgeImage = ImBridgeImageWarning(a);
            if (bridgeImage != null)
                report.Warnings.Add(bridgeImage);

            Summary.Write(env.Out, a, report, secrets);
            return new GridInitResult { ExitCode = 0, Report = report };
        }

        /// <summary>
        /// A Compose project made with <c>--im-bridge</c> names <c>halcyon-imbridge</c> in the registry it is given, and the default registry holds no such image: the instant-message bridge is experimental and
        /// built from source, so no release publishes it (docs/in-world-messaging.md). The text of the warning, or null when there is nothing to say (no bridge, no Compose project, or a registry other than the
        /// default, which is where the operator put their own build). A warning, not a refusal: the project is complete, and the image can be built and tagged afterwards.
        /// </summary>
        public static string ImBridgeImageWarning(GridAnswers a)
        {
            if (!a.ImBridge || !a.EmitCompose || a.ImageRegistry != DefaultImageRegistry)
                return null;

            string tag = a.ImageTag ?? "dev";
            return "The instant-message bridge image " + a.ImageRegistry + "/halcyon-imbridge:" + tag + " that the Compose project names is not published: the bridge is experimental and no release carries it. "
                + "Build it from a checkout of the version you run and tag it as the project names it: `REGISTRY=" + a.ImageRegistry + " VERSION=" + tag + " docker buildx bake -f deploy/docker/docker-bake.hcl halcyon-imbridge` "
                + "(docs/in-world-messaging.md), or build it under a registry of your own and give that to grid init with --image-registry; `docker compose up` cannot pull the bridge until then.";
        }

        /// <summary>The registry the images default to (the option's default): the one a release pushes the published images to, and the one that has no bridge.</summary>
        private static readonly string DefaultImageRegistry = AnswerOptions.All.Single(o => o.Name == "image-registry").Default;

        private static IEnumerable<string> DryRunSteps(GridAnswers a)
        {
            yield return "database: connect as " + a.DatabaseAdminUser + " to " + a.DatabaseHost + ":" + a.DatabasePort.ToString(CultureInfo.InvariantCulture) + " (not done in a dry run)";
            yield return "database: the core schema " + a.CoreSchema + " (created and loaded when it has no tables)";
            yield return "database: the region schema " + a.RdbSchema + " (created and loaded when it has no tables)";
            yield return "database: the limited account " + a.LimitedUser + "@" + a.LimitedUserHost + " (created when absent): " + string.Join(", ", DatabaseSetup.Grants) + " on "
                + string.Join(", ", new[] { a.CoreSchema, a.RdbSchema, a.WebsiteSchema }.Where(s => s != null)) + " and nothing else";
            yield return "database: the upgrade scripts of both schemas (whatever has not been applied)";
            yield return "first administrator: the account " + a.AdminFirstName + " " + a.AdminLastName + " (created when absent, with its starting inventory)";
            yield return "first administrator: the default outfit (worn by the account when it is made; from the library's [Library] default_outfit folder)";
            yield return "first administrator: the administrator role template applied";
        }

        private static string Ask(GridInitEnvironment env, string what, bool dryRun)
        {
            if (dryRun)
                return "dry-run-placeholder";
            return env.PromptSecret?.Invoke(what);
        }

        private static GridInitResult Wrong(GridInitEnvironment env, GridInitReport report, IEnumerable<string> problems)
        {
            foreach (string problem in problems)
                env.Error.WriteLine("halcyon-admin grid init: " + problem);
            env.Error.WriteLine("halcyon-admin grid init: nothing was done.");
            return new GridInitResult { ExitCode = 2, Report = report };
        }

        private static GridInitResult Failed(GridInitEnvironment env, GridInitReport report, string message)
        {
            env.Error.WriteLine("halcyon-admin grid init: " + message);
            foreach (StepResult step in report.Steps)
                env.Error.WriteLine("  done before the failure: " + step.Step + " (" + step.Detail + ")");
            return new GridInitResult { ExitCode = 1, Report = report };
        }
    }
}
