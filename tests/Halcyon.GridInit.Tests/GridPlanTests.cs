using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Halcyon.Configuration;
using Halcyon.GridInit;
using NUnit.Framework;

namespace Halcyon.GridInit.Tests
{
    [TestFixture]
    public class GridPlanTests
    {
        private static readonly Guid AdminId = Guid.Parse("11111111-2222-4333-8444-555555555555");

        internal static string RepositoryRoot()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null, "Halcyon.slnx not found above " + AppContext.BaseDirectory);
            return directory.FullName;
        }

        internal static GridPlan PlanOf(GridAnswers a, Guid? admin = null)
        {
            List<string> problems = new List<string>();
            SecretSet secrets = SecretSet.Resolve(a, new Dictionary<string, string>(), new SecretGenerator(), problems);
            Assert.That(problems, Is.Empty, string.Join("\n", problems));
            return GridPlanner.Plan(a, secrets, admin ?? AdminId);
        }

        internal static GridAnswers WithEverything(params (string Name, string Value)[] changes)
        {
            List<(string, string)> all = new List<(string, string)>
            {
                ("emit", "compose,systemd"), ("image-tag", "1.0.0"), ("shared-store", "compose"), ("metrics", "compose"), ("im-bridge", "true"), ("xmpp-domain", "im.example.org"), ("xmpp-server-host", "xmpp.internal"),
                ("xmpp-admin-api-url", "http://xmpp.internal:5281"), ("xmpp-admin-user", "invites@im.example.org"), ("regions", "3"), ("services-database-host", "db.internal"),
                ("website-url", "https://grid.example.org/"), ("grid-name", "Example \"Grid\" <One>"), ("grid-nick", "example"),
            };
            all.AddRange(changes);
            GridAnswers a = GridAnswers.From(Answers.Good(all.ToArray()), new SecretInputs { WhipPassword = "whip-password-1", XmppAdminPassword = "xmpp-password-1" });
            Assert.That(a.Problems, Is.Empty, string.Join("\n", a.Problems));
            return a;
        }

        private static string Text(GridPlan plan, string path) => plan.Files.Single(f => f.Path == path).Content;

        [Test]
        public void EveryTomlFileParsesWithTheConfigurationLayerAndSaysWhatTheAnswersSaid()
        {
            GridAnswers a = Answers.Make(("regions", "2"), ("region-base-port", "9100"), ("region-location-x", "1010"), ("region-location-y", "1020"), ("public-address", "grid.example.org"),
                ("grid-name", "My Grid"), ("grid-nick", "mygrid"), ("website-url", "https://example.org/"), ("region-name-prefix", "Isle"));
            GridPlan plan = PlanOf(a);

            foreach (PlannedFile file in plan.Files.Where(f => f.Path.EndsWith(".toml", StringComparison.Ordinal)))
                Assert.DoesNotThrow(() => TomlConfigSource.Parse(file.Content, file.Path), file.Path);

            IConfigSource halcyon = TomlConfigSource.Parse(Text(plan, "config/userserver/Halcyon.toml"), "Halcyon.toml");
            Assert.That(halcyon.Configs["Network"].GetString("grid_server_url"), Is.EqualTo("http://127.0.0.1:8001"));
            Assert.That(halcyon.Configs["Network"].GetString("user_server_url"), Is.EqualTo("http://127.0.0.1:8002"));
            Assert.That(halcyon.Configs["Network"].GetString("messaging_server_url"), Is.EqualTo("http://127.0.0.1:8006"));
            Assert.That(halcyon.Configs["Network"].GetString("hostname"), Is.EqualTo("grid.example.org"));
            Assert.That(halcyon.Configs["InventoryService"].GetString("public_url"), Is.EqualTo("http://grid.example.org:8004"));
            Assert.That(halcyon.Configs["InventoryService"].GetString("control_url"), Is.EqualTo("http://127.0.0.1:8005"));
            Assert.That(halcyon.Configs["Messaging"].GetString("OfflineMessageService"), Is.EqualTo("http://127.0.0.1:8008"));
            Assert.That(halcyon.Configs["GridPages"].GetString("public_url"), Is.EqualTo("http://grid.example.org:8009"));
            Assert.That(halcyon.Configs["GridInfo"].GetString("gridname"), Is.EqualTo("My Grid"));
            Assert.That(halcyon.Configs["GridInfo"].GetString("gridnick"), Is.EqualTo("mygrid"));
            Assert.That(halcyon.Configs["GridInfo"].GetString("login"), Is.EqualTo("http://grid.example.org:8002/"));
            Assert.That(halcyon.Configs["GridInfo"].GetString("about"), Is.EqualTo("https://example.org/"));

            for (int i = 0; i < 2; i++)
            {
                string dir = "config/region-" + (9100 + i);
                Assert.That(Text(plan, dir + "/Halcyon.toml"), Is.EqualTo(Text(plan, "config/userserver/Halcyon.toml")), "one grid-wide file, as each process's own copy");
                IConfig region = TomlConfigSource.Parse(Text(plan, dir + "/Regions/region.toml"), "region.toml").Configs["Region"];
                Assert.That(region.GetString("sim_name"), Is.EqualTo("Isle " + (i + 1)));
                Assert.That(region.GetString("sim_location_x"), Is.EqualTo((1010 + i).ToString()));
                Assert.That(region.GetString("sim_location_y"), Is.EqualTo("1020"));
                Assert.That(region.GetString("internal_ip_port"), Is.EqualTo((9100 + i).ToString()));
                Assert.That(region.GetString("external_host_name"), Is.EqualTo("grid.example.org"));
                Assert.That(region.GetString("master_avatar_uuid"), Is.EqualTo(AdminId.ToString()));
                Assert.That(region.GetString("master_avatar_first"), Is.EqualTo("Grid"));
                Assert.That(region.GetString("master_avatar_last"), Is.EqualTo("Owner"));
                Assert.That(Guid.TryParse(region.GetString("sim_UUID"), out _), Is.True);
            }
        }

        [Test]
        public void ARegionFileSetsNoPrimLimitsSoTheDefaultsApply()
        {
            // nonphysical_prim_max is the region's prim COUNT limit in spite of its name (RegionInfo.PrimLimit, brief 65); grid init wrote 256 there, meaning to limit the size
            // of a prim, and every region it made had room for 256 prims. The sizes are max_prim_size and physical_prim_max, the [Startup] defaults 256 and 10 when unset.
            // What the region does with the file as written is PrimCountAndSizeLimitsTests in the region tests.
            GridPlan plan = PlanOf(Answers.Make(("regions", "2")));
            string[] keys = { "nonphysical_prim_max", "prim_limit", "max_prim_size", "physical_prim_max", "object_capacity" };

            PlannedFile[] regionFiles = plan.Files.Where(f => f.Path.EndsWith("/Regions/region.toml", StringComparison.Ordinal)).ToArray();
            Assert.That(regionFiles, Has.Length.EqualTo(2));
            foreach (PlannedFile file in regionFiles)
            {
                IConfig region = TomlConfigSource.Parse(file.Content, file.Path).Configs["Region"];
                foreach (string key in keys)
                    Assert.That(region.Get(key), Is.Null, file.Path + ": " + key);
            }

            foreach (string name in new[] { "region-a.toml", "region-b.toml" })
            {
                IConfig region = TomlConfigSource.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), "deploy", "compose", "config", "regions", name)), name).Configs["Region"];
                foreach (string key in keys)
                    Assert.That(region.Get(key), Is.Null, "the Compose test grid's " + name + ": " + key);
            }
        }

        [Test]
        public void TheCurrencySymbolIsHalByDefaultAndOneAnswerSetsItForTheUserServerAndTheRegions()
        {
            // Brief 53 D1: the two processes cannot see each other's setting, so the one answer is written to both. The user server's file used to say
            // currency_symbol="" (which overrode any default and showed the viewer's own OS$ on the login screen).
            foreach ((string symbol, string expected) in new[] { (null, "hal$"), ("Elsewhere$", "Elsewhere$") })
            {
                GridPlan plan = symbol == null ? PlanOf(Answers.Make()) : PlanOf(Answers.Make(("currency-symbol", symbol)));

                XElement user = XDocument.Parse(Text(plan, "config/userserver/UserServer_Config.xml")).Root.Element("Config");
                Assert.That(user.Attribute("currency_symbol").Value, Is.EqualTo(expected), "the user server's login response");
                IConfigSource halcyon = TomlConfigSource.Parse(Text(plan, "config/userserver/Halcyon.toml"), "Halcyon.toml");
                Assert.That(halcyon.Configs["Economy"].GetString("CurrencySymbol"), Is.EqualTo(expected), "the regions' messages and announcement");
            }
        }

        [Test]
        public void ACurrencySymbolTheUserServersFileWouldReadAsAnEnvironmentVariableIsRefused()
        {
            // A value of that file that starts with $ names an environment variable (secrets/*.env), so a symbol such as "$" would be a lookup, not a symbol.
            GridAnswers a = GridAnswers.From(Answers.Good(("currency-symbol", "$USD")), Answers.GoodSecrets());

            Assert.That(a.Problems, Has.Some.Contains("--currency-symbol"));
            Assert.That(GridAnswers.From(Answers.Good(("currency-symbol", "")), Answers.GoodSecrets()).Problems, Has.Some.Contains("--currency-symbol"), "an empty symbol is the old behaviour (OS$ on the login screen), not a setting");
        }

        [Test]
        public void TheRegionsGetDistinctIdsThatDoNotChangeBetweenRuns()
        {
            GridAnswers a = Answers.Make(("regions", "3"));

            GridPlan first = PlanOf(a);
            GridPlan second = PlanOf(a);
            List<string> ids = Enumerable.Range(9000, 3).Select(p => Regex.Match(Text(first, "config/region-" + p + "/Regions/region.toml"), "sim_UUID = \"([^\"]+)\"").Groups[1].Value).ToList();

            Assert.That(ids.Distinct().Count(), Is.EqualTo(3));
            Assert.That(Text(first, "config/region-9001/Regions/region.toml"), Is.EqualTo(Text(second, "config/region-9001/Regions/region.toml")));

            GridPlan otherDatabase = PlanOf(Answers.Make(("regions", "3"), ("schema", "othergrid"), ("rdb-schema", "othergrid_rdb")));
            Assert.That(Text(otherDatabase, "config/region-9000/Regions/region.toml"), Is.Not.EqualTo(Text(first, "config/region-9000/Regions/region.toml")));
        }

        [Test]
        public void EveryXmlFileParsesAndEveryDollarVariableIsDefinedInThatProcessSecretFile()
        {
            GridPlan plan = PlanOf(WithEverything());

            foreach (ServiceSpec service in plan.Services.Where(s => s.ConfigDirectory != null))
            {
                Dictionary<string, string> secrets = service.Secrets.ToDictionary(p => p.Key, p => p.Value);
                foreach (PlannedFile xml in plan.Files.Where(f => f.Path.StartsWith(service.ConfigDirectory + "/", StringComparison.Ordinal) && f.Path.EndsWith(".xml", StringComparison.Ordinal)))
                {
                    XElement config = XDocument.Parse(xml.Content).Root.Element("Config");
                    Assert.That(config, Is.Not.Null, xml.Path);
                    foreach (XAttribute attribute in config.Attributes().Where(x => x.Value.StartsWith("$", StringComparison.Ordinal)))
                        Assert.That(secrets.ContainsKey(attribute.Value.Substring(1)), Is.True, xml.Path + " " + attribute.Name + " reads " + attribute.Value + ", which secrets/" + service.Name + ".env does not define");
                }
            }

            XElement user = XDocument.Parse(Text(plan, "config/userserver/UserServer_Config.xml")).Root.Element("Config");
            Assert.That(user.Attribute("default_X").Value, Is.EqualTo("1000"));
            Assert.That(user.Attribute("default_startup_message").Value, Is.EqualTo("Welcome to Example \"Grid\" <One>"), "a name with markup characters is escaped, not broken");
            Assert.That(user.Attribute("default_grid_server").Value, Is.EqualTo("http://127.0.0.1:8001/"));
        }

        [Test]
        public void NoSecretValueIsInAnyFileButTheSecretFilesAndEachSecretFileIsOnlyWhatItsProcessNeeds()
        {
            GridPlan plan = PlanOf(WithEverything());
            List<string> values = plan.Secrets.All.Values.Concat(new[] { "whip-password-1", "xmpp-password-1" }).Distinct().ToList();

            foreach (PlannedFile file in plan.Files.Where(f => !f.Secret))
                foreach (string value in values)
                    Assert.That(file.Content, Does.Not.Contain(value), file.Path + " holds a secret");

            Assert.That(plan.Files.Where(f => f.Secret).Select(f => f.Path), Has.All.StartWith("secrets/"));
            Assert.That(plan.Files.Where(f => f.Path.StartsWith("secrets/", StringComparison.Ordinal)), Has.All.Matches<PlannedFile>(f => f.Secret));

            // The gridserver alone holds the WHIP URL among the grid servers; the user server has neither the aperture token nor (on a grid without the bridge) the offline token.
            Assert.That(Text(plan, "secrets/gridserver.env"), Does.Contain("HALCYON_WHIP_URL"));
            Assert.That(Text(plan, "secrets/userserver.env"), Does.Not.Contain("HALCYON_WHIP_URL").And.Not.Contain(plan.Secrets[SecretNames.ApertureToken]));
            Assert.That(Text(plan, "secrets/aperture.env"), Does.Not.Contain(plan.Secrets[SecretNames.DatabasePassword]));

            GridPlan withService = PlanOf(WithEverything(("im-bridge", null)));
            Assert.That(Text(withService, "secrets/userserver.env"), Does.Not.Contain(withService.Secrets[SecretNames.OfflineToken]));
            Assert.That(Text(withService, "secrets/offlinemessages.env"), Does.Not.Contain(withService.Secrets[SecretNames.GridKey]));
        }

        [Test]
        public void ThePlanIsAFunctionOfItsInputs()
        {
            GridAnswers a = WithEverything();
            List<string> problems = new List<string>();
            SecretSet secrets = SecretSet.Resolve(a, new Dictionary<string, string>(), new SecretGenerator(), problems);

            GridPlan one = GridPlanner.Plan(a, secrets, AdminId);
            GridPlan two = GridPlanner.Plan(a, secrets, AdminId);

            Assert.That(one.Files.Select(f => f.Path + "\n" + f.Content), Is.EqualTo(two.Files.Select(f => f.Path + "\n" + f.Content)));
        }

        [Test]
        public void TheDatabaseTheProcessesUseIsTheOneGivenForThemAndTheLimitedAccount()
        {
            GridAnswers a = WithEverything(("limited-user", "gridrun"), ("schema", "core1"), ("rdb-schema", "regions1"), ("services-database-port", "3307"));
            GridPlan plan = PlanOf(a);
            string password = plan.Secrets[SecretNames.DatabasePassword];

            Dictionary<string, string> user = EnvFile.Parse(Text(plan, "secrets/userserver.env"));
            Assert.That(user["HALCYON_CORE_CONNECTION"], Is.EqualTo("Server=db.internal;Port=3307;Database=core1;User ID=gridrun;Password=" + password + ";Pooling=True;Min Pool Size=0;SslMode=Required;"));

            Dictionary<string, string> regions = EnvFile.Parse(Text(plan, "secrets/regions.env"));
            Assert.That(regions["HALCYON__STARTUP__STORAGE_CONNECTION_STRING"], Does.Contain("Database=regions1;"));
            Assert.That(regions["HALCYON__STARTUP__RDB_CONNECTION_TEMPLATE"], Is.EqualTo("Database=regions1;User ID=gridrun;Password=" + password + ";Pooling=True;Min Pool Size=0;SslMode=Required;"));
            Assert.That(regions["HALCYON__PROFILE__PROFILECONNSTRING"], Does.Contain("Min Pool Size=5;"));
            Assert.That(regions["HALCYON__NETWORK__ASSET_SERVER_URL"], Is.EqualTo("whip://whip-password-1@whip.example.org:32700"));
        }

        [Test]
        public void ADatabaseThatIsNotOnThisMachineIsReachedOverTlsAndOneThatIsDoesNotAskForIt()
        {
            string remote = EnvFile.Parse(Text(PlanOf(Answers.Make(("database-host", "db.example.org"))), "secrets/userserver.env"))["HALCYON_CORE_CONNECTION"];
            Assert.That(remote, Does.EndWith("Min Pool Size=0;SslMode=Required;"));
            GridPlan local = PlanOf(Answers.Make());
            Assert.That(EnvFile.Parse(Text(local, "secrets/userserver.env"))["HALCYON_CORE_CONNECTION"], Does.Not.Contain("SslMode"));
            Assert.That(EnvFile.Parse(Text(local, "secrets/regions.env"))["HALCYON__STARTUP__RDB_CONNECTION_TEMPLATE"], Does.Not.Contain("SslMode"));

            // The processes' address decides theirs, grid init's own connection follows --database-host; --database-tls overrides both.
            GridAnswers split = Answers.Make(("database-host", "127.0.0.1"), ("services-database-host", "db.internal"));
            Assert.That(split.AdminSslMode, Is.Null);
            Assert.That(split.ProcessSslMode, Is.EqualTo("Required"));
            GridPlan remoteTemplate = PlanOf(Answers.Make(("database-host", "db.example.org")));
            Assert.That(EnvFile.Parse(Text(remoteTemplate, "secrets/regions.env"))["HALCYON__STARTUP__RDB_CONNECTION_TEMPLATE"], Does.EndWith("SslMode=Required;"));
            Assert.That(EnvFile.Parse(Text(PlanOf(Answers.Make(("database-host", "db.example.org"), ("database-tls", "disabled"))), "secrets/userserver.env"))["HALCYON_CORE_CONNECTION"], Does.EndWith("SslMode=None;"));
            Assert.That(EnvFile.Parse(Text(PlanOf(Answers.Make(("database-tls", "required"))), "secrets/userserver.env"))["HALCYON_CORE_CONNECTION"], Does.EndWith("SslMode=Required;"));
            Assert.That(Answers.Make(("database-tls", "maybe")).Problems, Has.Some.Contains("--database-tls is required, preferred or disabled"));
        }

        [Test]
        public void TheGridPagesKeepTheirPlainHttpWarningUnlessAProxyIsDeclared()
        {
            GridAnswers plain = GridAnswers.From(Answers.Good(("emit", "compose"), ("services-database-host", "db.internal"), ("image-tag", "1.0.0")), Answers.GoodSecrets());
            GridAnswers proxied = GridAnswers.From(Answers.Good(("emit", "compose"), ("services-database-host", "db.internal"), ("image-tag", "1.0.0"), ("behind-tls-proxy", "true")), Answers.GoodSecrets());

            Assert.That(PlanOf(plain).Services.Single(s => s.Name == "gridpages").ComposeEnv.Select(p => p.Key), Does.Not.Contain("HALCYON__GRIDPAGES__BEHIND_TLS_PROXY"));
            Assert.That(PlanOf(proxied).Services.Single(s => s.Name == "gridpages").ComposeEnv.Select(p => p.Key), Does.Contain("HALCYON__GRIDPAGES__BEHIND_TLS_PROXY"));
            Assert.That(PlanOf(plain).Services.Single(s => s.Name == "offlinemessages").ComposeEnv.Select(p => p.Key), Does.Contain("HALCYON__OFFLINEMESSAGES__BEHIND_TLS_PROXY"), "an internal port that is not published stays acknowledged");
        }

        [Test]
        public void TheAccountServiceSecretIsOneValueInTheUserServersFileAndTheGridPagesAndInNoOtherProcessAndTheRegionsDoNotHoldIt()
        {
            GridPlan plan = PlanOf(WithEverything());
            string secret = plan.Secrets[SecretNames.AccountServiceToken];

            Assert.That(secret, Is.Not.EqualTo(plan.Secrets[SecretNames.PagesToken]), "its own secret: not the pages' region token, not the grid key");
            Assert.That(secret, Is.Not.EqualTo(plan.Secrets[SecretNames.GridKey]));
            Assert.That(plan.Services.Single(s => s.Name == "userserver").Secrets.Single(p => p.Key == "HALCYON__ACCOUNTSERVICE__TOKEN").Value, Is.EqualTo(secret));
            Assert.That(plan.Services.Single(s => s.Name == "gridpages").Secrets.Single(p => p.Key == "HALCYON__GRIDPAGES__ACCOUNT_SERVICE_TOKEN").Value, Is.EqualTo(secret));
            Assert.That(plan.Services.Where(s => s.Name != "userserver" && s.Name != "gridpages").SelectMany(s => s.Secrets.Concat(s.Env)).Select(p => p.Value), Does.Not.Contain(secret));
            Assert.That(EnvFile.Parse(Text(plan, "secrets/secrets.env"))[SecretNames.AccountServiceToken], Is.EqualTo(secret));
            foreach (PlannedFile file in plan.Files.Where(f => !f.Path.StartsWith("secrets/", StringComparison.Ordinal)))
                Assert.That(file.Content, Does.Not.Contain(secret), file.Path + " is not a secrets file");
        }

        [Test]
        public void TheTwoFactorKeyIsInTheUserServersSecretsFileAndInNoOtherProcessAndTheSwitchIsLeftOff()
        {
            GridPlan plan = PlanOf(WithEverything());
            string key = plan.Secrets[SecretNames.TwoFactorKey];

            Assert.That(key, Has.Length.EqualTo(64).And.Matches("^[0-9a-f]{64}$"));
            Assert.That(plan.Services.Single(s => s.Name == "userserver").Secrets.Single(p => p.Key == "HALCYON__TWOFACTOR__SECRET_KEY").Value, Is.EqualTo(key));
            Assert.That(plan.Services.Where(s => s.Name != "userserver").SelectMany(s => s.Secrets.Concat(s.Env).Concat(s.ComposeEnv).Concat(s.SystemdEnv)).Select(p => p.Value), Does.Not.Contain(key), "the pages, the regions and the other servers never hold it");
            Assert.That(plan.Services.Single(s => s.Name == "userserver").Env.Concat(plan.Services.Single(s => s.Name == "userserver").ComposeEnv).Select(p => p.Key), Does.Not.Contain("HALCYON__TWOFACTOR__ENABLED"), "two-factor login is off until the operator turns it on");
            Assert.That(EnvFile.Parse(Text(plan, "secrets/secrets.env"))[SecretNames.TwoFactorKey], Is.EqualTo(key));
            foreach (PlannedFile file in plan.Files.Where(f => !f.Path.StartsWith("secrets/", StringComparison.Ordinal)))
                Assert.That(file.Content, Does.Not.Contain(key), file.Path + " is not a secrets file");
        }

        [Test]
        public void TheGridPagesAreToldWhereTheUserServerIsAndWhichProxiesAreBelieved()
        {
            GridPlan plain = PlanOf(Answers.Make(("emit", "compose")));
            GridPlan caddy = PlanOf(WithEverything(("emit", "compose"), ("tls", "caddy"), ("region-address", "regions.example.org"), ("region-ip", "203.0.113.5"), ("public-address", "grid.example.org")));

            Assert.That(plain.Services.Single(s => s.Name == "gridpages").Env.Single(p => p.Key == "HALCYON__GRIDPAGES__ACCOUNT_SERVICE_URL").Value,
                Is.EqualTo("http://" + plain.Answers.ServicesAddress + ":" + GridPorts.UserServer), "the user server's own port on the private network");
            string[] userProxies = caddy.Services.Single(s => s.Name == "userserver").ComposeEnv.Where(p => p.Key == "HALCYON__USERSERVER__TRUSTED_PROXIES").Select(p => p.Value).ToArray();
            string[] pagesProxies = caddy.Services.Single(s => s.Name == "gridpages").ComposeEnv.Where(p => p.Key == "HALCYON__GRIDPAGES__TRUSTED_PROXIES").Select(p => p.Value).ToArray();
            Assert.That(pagesProxies, Is.EqualTo(userProxies), "the pages believe the proxy the user server does");
            Assert.That(pagesProxies, Is.Not.Empty);
            Assert.That(plain.Services.Single(s => s.Name == "gridpages").ComposeEnv.Select(p => p.Key), Does.Not.Contain("HALCYON__GRIDPAGES__TRUSTED_PROXIES"), "no proxy, none believed");
        }

        [Test]
        public void ThePasswordOfTheLimitedAccountIsTheOnlyAccountTheProcessesConnectAs()
        {
            GridPlan plan = PlanOf(WithEverything());

            foreach (PlannedFile file in plan.Files.Where(f => f.Secret && f.Path != "secrets/secrets.env"))
                foreach (KeyValuePair<string, string> line in EnvFile.Parse(file.Content).Where(l => l.Value.Contains("User ID=", StringComparison.Ordinal)))
                    Assert.That(line.Value, Does.Contain("User ID=halcyon;").And.Not.Contain("root"), file.Path + " " + line.Key);
        }

        [Test]
        public void TheSharedStoreAndTheBridgesOwnUserAreWiredOnlyWhereTheyBelong()
        {
            GridPlan plan = PlanOf(WithEverything());
            string store = plan.Secrets[SecretNames.SharedStorePassword];
            string bridgeStore = plan.Secrets[SecretNames.ImBridgeValkeyPassword];

            Assert.That(EnvFile.Parse(Text(plan, "secrets/userserver.env"))["HALCYON__SHAREDSTORE__CONNECTION"], Is.EqualTo("valkey:6379,password=" + store));
            Assert.That(EnvFile.Parse(Text(plan, "secrets/inventoryserver.env"))["HALCYON__SHAREDSTORE__CONNECTION"], Is.EqualTo("valkey:6379,password=" + store));
            Assert.That(EnvFile.Parse(Text(plan, "secrets/imbridge.env"))["HALCYON__SHAREDSTORE__CONNECTION"], Is.EqualTo("valkey:6379,user=imbridge,password=" + bridgeStore), "the bridge never holds the default user's password");
            Assert.That(Text(plan, "secrets/imbridge.env"), Does.Not.Contain(store));
            Assert.That(Text(plan, "secrets/regions.env"), Does.Not.Contain("SHAREDSTORE"), "regions do not use the store");

            GridPlan none = PlanOf(Answers.Make());
            Assert.That(none.Files.Select(f => f.Content), Has.None.Contain("SHAREDSTORE"));
        }

        [Test]
        public void WithTheBridgeTheRegionsOfflineUrlCarriesTheSecretAndTheServiceSettingIsLeftOut()
        {
            GridPlan plan = PlanOf(WithEverything());
            string hook = plan.Secrets[SecretNames.OfflineHookSecret];

            Assert.That(EnvFile.Parse(Text(plan, "secrets/regions.env"))["HALCYON__MESSAGING__OFFLINEMESSAGEURL"], Is.EqualTo("http://127.0.0.1:8011/offline-hook/" + hook));
            Assert.That(Text(plan, "secrets/regions.env"), Does.Not.Contain("OFFLINEMESSAGETOKEN"));
            Assert.That(TomlConfigSource.Parse(Text(plan, "config/userserver/Halcyon.toml"), "h").Configs["Messaging"].GetString("OfflineMessageService", "none"), Is.EqualTo("none"));
            Assert.That(plan.Services.Select(s => s.Name), Does.Contain("imbridge"));
            Assert.That(Text(plan, "config/imbridge/imbridge.toml"), Does.Contain("offline_upstream = \"none\""));
        }

        [Test]
        public void WithTheBridgeThePlanHasNoBuiltInOfflineServiceAndTheBridgeHasNoUpstreamToIt()
        {
            // The bridge and the built-in offline message service are exclusive on a grid (ADR messaging/0001 amendment 5): a region cannot use both, and the bridge no longer chains to the service.
            GridPlan plan = PlanOf(WithEverything());

            Assert.That(plan.Services.Select(s => s.Name), Does.Not.Contain("offlinemessages"));
            Assert.That(plan.Files.Select(f => f.Path), Has.None.Contain("offlinemessages"));
            Assert.That(plan.Secrets.Has(SecretNames.OfflineToken), Is.False, "the service's token is not made when there is no service");
            Assert.That(Text(plan, "compose.yaml"), Does.Not.Contain("offlinemessages"));
            Assert.That(Text(plan, "secrets/imbridge.env"), Does.Not.Contain("OFFLINE_UPSTREAM"));
            Assert.That(plan.Services.Single(s => s.Name == "imbridge").Env.Select(p => p.Key), Has.None.Contain("OFFLINE_UPSTREAM"));
            Assert.That(plan.Services.Single(s => s.Name == "imbridge").After, Does.Not.Contain("offlinemessages"));
            Assert.That(Text(plan, "config/gridpages/gridpages.toml"), Does.Not.Contain("offline-messages"));
            Assert.That(plan.Files.Where(f => f.Path.StartsWith("systemd/", StringComparison.Ordinal)).Select(f => f.Path), Has.None.Contain("offlinemessages"));

            // And the other way: without the bridge the built-in service is there, the regions are pointed at it and nothing speaks of the bridge.
            GridPlan without = PlanOf(WithEverything(("im-bridge", null)));
            Assert.That(without.Services.Select(s => s.Name), Does.Contain("offlinemessages").And.Not.Contain("imbridge"));
            Assert.That(EnvFile.Parse(Text(without, "secrets/regions.env")), Does.ContainKey("HALCYON__MESSAGING__OFFLINEMESSAGETOKEN").And.Not.ContainKey("HALCYON__MESSAGING__OFFLINEMESSAGEURL"));
        }

        [Test]
        public void APlanThatHoldsTheBuiltInOfflineServiceAndTheBridgeIsRefusedWithOneClearError()
        {
            List<ServiceSpec> withBridge = PlanOf(WithEverything()).Services.ToList();
            List<ServiceSpec> withService = PlanOf(WithEverything(("im-bridge", null))).Services.ToList();
            Assert.DoesNotThrow(() => GridPlanner.RefuseBothOfflineStores(withBridge));
            Assert.DoesNotThrow(() => GridPlanner.RefuseBothOfflineStores(withService));

            List<ServiceSpec> both = withBridge.Concat(withService.Where(s => s.Name == "offlinemessages")).ToList();
            GridInitException e = Assert.Throws<GridInitException>(() => GridPlanner.RefuseBothOfflineStores(both));
            Assert.That(e.Message, Does.Contain("exclusive").And.Contain("offline message service").And.Contain("instant-message bridge").And.Contain("offline_upstream_url"));
            Assert.That(e.Message, Does.Not.Contain("\n"), "one line");

            // A region whose offline URL is the bridge's, beside the service, is the same mistake from the other side.
            List<ServiceSpec> regionsOnTheBridge = withService.ToList();
            ServiceSpec region = regionsOnTheBridge.First(s => s.IsRegion);
            region.Secrets.Add(new KeyValuePair<string, string>("HALCYON__MESSAGING__OFFLINEMESSAGEURL", "http://127.0.0.1:8011/offline-hook/x"));
            Assert.Throws<GridInitException>(() => GridPlanner.RefuseBothOfflineStores(regionsOnTheBridge));
        }

        [Test]
        public void TheProcessesAreTheComposeGridsAndNothingIsInventedOrForgotten()
        {
            string root = RepositoryRoot();
            string compose = File.ReadAllText(Path.Combine(root, "deploy", "compose", "compose.yaml")) + File.ReadAllText(Path.Combine(root, "deploy", "compose", "compose.phone.yaml"));
            HashSet<string> images = Regex.Matches(compose, "/(halcyon-[a-z]+):\\$\\{HALCYON_TAG").Select(m => m.Groups[1].Value).ToHashSet();
            images.Remove("halcyon-tools");

            // The bridge and the built-in offline message service are exclusive: the Compose files hold both, a plan only ever one.
            HashSet<string> planned = PlanOf(WithEverything()).Services.Select(s => s.Image).ToHashSet();
            planned.UnionWith(PlanOf(WithEverything(("im-bridge", null))).Services.Select(s => s.Image));
            Assert.That(planned, Is.EquivalentTo(images), "a service added to the Compose grid is one more entry in GridPlanner.Services");
            Assert.That(PlanOf(WithEverything()).Services.Select(s => s.Image), Does.Not.Contain("halcyon-offlinemessages"));
        }

        [Test]
        public void EveryVariableTheCatalogSetsIsOneTheComposeGridSetsOrAKeyTheServiceReads()
        {
            string root = RepositoryRoot();
            // The TLS overlay too (ADR 0030): the settings the TLS plans add are the ones the test grid's overlay sets.
            string compose = File.ReadAllText(Path.Combine(root, "deploy", "compose", "compose.yaml")) + File.ReadAllText(Path.Combine(root, "deploy", "compose", "compose.phone.yaml"))
                + File.ReadAllText(Path.Combine(root, "deploy", "compose", "compose.tls.yaml"));
            GridPlan[] plans =
            {
                PlanOf(WithEverything()),
                PlanOf(WithEverything(("emit", "compose"), ("tls", "caddy"), ("public-address", "grid.example.org"), ("region-address", "sim.example.org"), ("region-ip", "203.0.113.10"))),
                PlanOf(WithEverything(("tls", "external"), ("public-address", "grid.example.org"), ("region-address", "sim.example.org"), ("region-ip", "203.0.113.10"), ("trusted-proxies", "10.0.0.5"))),
            };

            // Settings the deployment adds that the test grid does not set, and the sample that documents each key.
            Dictionary<string, string> extra = new Dictionary<string, string>
            {
                ["HALCYON__OFFLINEMESSAGES__LISTEN_ADDRESS"] = "bin/offlinemessages.sample.toml:listen_address",
            };

            foreach (KeyValuePair<string, string> pair in plans.SelectMany(plan => plan.Services).SelectMany(s => s.Secrets.Concat(s.Env).Concat(s.ComposeEnv).Concat(s.SystemdEnv)).Distinct())
            {
                if (extra.TryGetValue(pair.Key, out string where))
                {
                    string[] parts = where.Split(':');
                    Assert.That(File.ReadAllText(Path.Combine(root, parts[0])), Does.Contain(parts[1]), pair.Key);
                }
                else
                {
                    Assert.That(Regex.IsMatch(compose, "(?m)^\\s*" + Regex.Escape(pair.Key) + ":"), Is.True, pair.Key + " is not set by deploy/compose: a typo, or a setting to document in `extra`");
                }
            }
        }

        [Test]
        public void ARegionIsItsOwnProcessWithItsOwnConfigurationDirectoryAndTheSameSecrets()
        {
            GridPlan plan = PlanOf(WithEverything(("regions", "3")));
            List<ServiceSpec> regions = plan.Services.Where(s => s.IsRegion).ToList();

            Assert.That(regions.Select(r => r.Name), Is.EqualTo(new[] { "region-9000", "region-9001", "region-9002" }));
            Assert.That(regions.Select(r => r.ConfigDirectory).Distinct().Count(), Is.EqualTo(3));
            Assert.That(regions.Select(r => r.SecretFile).Distinct().Single(), Is.EqualTo("secrets/regions.env"));
            Assert.That(regions.Select(r => r.GraceSeconds), Has.All.EqualTo(60));
            Assert.That(plan.Services.Where(s => !s.IsRegion).Select(s => s.GraceSeconds), Has.All.EqualTo(30));
            Assert.That(regions[1].Env.Single(p => p.Key == "HALCYON__NETWORK__HTTP_LISTENER_PORT").Value, Is.EqualTo("9001"));
        }

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public void ComposeNeedsLoopbackServicesAndADatabaseAddressAContainerCanReach()
        {
            GridAnswers wrongServices = GridAnswers.From(Answers.Good(("emit", "compose"), ("services-address", "10.0.0.5"), ("services-database-host", "db.internal")), Answers.GoodSecrets());
            Assert.That(GridPlanner.Check(wrongServices), Has.Some.Contains("--services-address must be 127.0.0.1"));

            GridAnswers loopbackDatabase = GridAnswers.From(Answers.Good(("emit", "compose")), Answers.GoodSecrets());
            Assert.That(GridPlanner.Check(loopbackDatabase), Has.Some.Contains("--services-database-host"));

            GridAnswers fine = GridAnswers.From(Answers.Good(("emit", "compose"), ("services-database-host", "db.internal")), Answers.GoodSecrets());
            Assert.That(GridPlanner.Check(fine), Is.Empty);

            GridAnswers systemd = GridAnswers.From(Answers.Good(("emit", "systemd")), Answers.GoodSecrets());
            Assert.That(GridPlanner.Check(systemd), Is.Empty, "units on the machine reach a database on 127.0.0.1");
        }

        [Test]
        public void AFeatureAddedOnALaterRunAddsItsSecretsAndLeavesEveryExistingOneAlone()
        {
            string output = Path.Combine(Path.GetTempPath(), "halcyon-merge-" + Guid.NewGuid().ToString("N"));
            try
            {
                (string, string)[] basics = { ("output", output), ("services-database-host", "db.internal") };
                GridAnswers one = GridAnswers.From(Answers.Good(basics), Answers.GoodSecrets());
                SecretSet first = SecretSet.Resolve(one, new Dictionary<string, string>(), new SecretGenerator(), new List<string>());
                new OutputWriter(output, false, false).Write(GridPlanner.Plan(one, first, AdminId).Files);
                string userBefore = File.ReadAllText(Path.Combine(output, "secrets", "userserver.env"));

                // Run two: the store and the metrics are added, with no --force. The secrets come from the file, as the runner reads them.
                GridAnswers two = GridAnswers.From(Answers.Good(basics.Concat(new[] { ("emit", "compose"), ("shared-store", "compose"), ("metrics", "compose") }).ToArray()), Answers.GoodSecrets());
                Dictionary<string, string> stored = EnvFile.Parse(File.ReadAllText(Path.Combine(output, "secrets", "secrets.env")));
                List<string> problems = new List<string>();
                SecretSet second = SecretSet.Resolve(two, stored, new SecretGenerator(), problems);
                Assert.That(problems, Is.Empty);
                IReadOnlyList<FileResult> results = new OutputWriter(output, false, false).Write(GridPlanner.Plan(two, second, AdminId).Files.Where(f => f.Secret));

                Dictionary<string, string> secrets = EnvFile.Parse(File.ReadAllText(Path.Combine(output, "secrets", "secrets.env")));
                foreach (string name in stored.Keys)
                    Assert.That(secrets[name], Is.EqualTo(stored[name]), name + " was changed");
                Assert.That(secrets.Keys, Does.Contain(SecretNames.SharedStorePassword).And.Contain(SecretNames.GrafanaPassword));
                Assert.That(results.Single(r => r.Path == "secrets/secrets.env").Outcome, Is.EqualTo(FileOutcome.Merged));
                Assert.That(results.Single(r => r.Path == "secrets/userserver.env").Outcome, Is.EqualTo(FileOutcome.Merged), "the user server now has the store's connection");
                Assert.That(File.ReadAllText(Path.Combine(output, "secrets", "userserver.env")), Does.StartWith(userBefore).And.Contain("HALCYON__SHAREDSTORE__CONNECTION=valkey:6379,password=" + secrets[SecretNames.SharedStorePassword]));
                Assert.That(results.Single(r => r.Path == "secrets/valkey.env").Outcome, Is.EqualTo(FileOutcome.Created));
                Assert.That(results.Single(r => r.Path == "secrets/grafana.env").Outcome, Is.EqualTo(FileOutcome.Created));
                Assert.That(results.Single(r => r.Path == "secrets/gridserver.env").Outcome, Is.EqualTo(FileOutcome.Unchanged));
            }
            finally
            {
                if (Directory.Exists(output))
                    Directory.Delete(output, true);
            }
        }

        [Test]
        public void TheSecretsFileListsEveryNameAndTheOtherSecretFilesAreMadeFromIt()
        {
            GridPlan plan = PlanOf(WithEverything());
            Dictionary<string, string> file = EnvFile.Parse(Text(plan, "secrets/secrets.env"));

            Assert.That(file.Keys, Is.EquivalentTo(SecretSet.Needed(plan.Answers, plan.Secrets.All)));
            foreach (string name in file.Keys)
                Assert.That(file[name], Is.EqualTo(plan.Secrets[name]));
            Assert.That(file.ContainsKey("XMPP_COMPONENT_SECRET"), Is.True);
        }
    }
}
