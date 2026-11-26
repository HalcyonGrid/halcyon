using NUnit.Framework;

namespace Halcyon.Database.Tests
{
    /// <summary>
    /// The command line is the one hc-database.exe had: grids script it (the Windows setup guide runs
    /// <c>hc-database --init --type=core --host=localhost --schema=... --user=root --password=...</c>, the wiki
    /// <c>--type core -h host -u user -p password</c>), so every form that worked must keep working.
    /// </summary>
    [TestFixture]
    public class CommandLineOptionsTests
    {
        private static CommandLineOptions Parse(params string[] args)
        {
            return CommandLineOptions.Parse(args);
        }

        [Test]
        public void IfEmptyIsAFlag()
        {
            Assert.That(CommandLineOptions.Parse(new[] { "--init", "--if-empty" }).IfEmpty, Is.True);
            Assert.That(CommandLineOptions.Parse(new[] { "--init" }).IfEmpty, Is.False);
        }

        [Test]
        public void UpgradeExistingGoesWithInitAndIfEmpty()
        {
            Assert.That(Parse("--init", "--if-empty", "--upgrade-existing").UpgradeExisting, Is.True);
            Assert.That(Parse("--init", "--if-empty", "--upgrade-existing").Errors, Is.Empty);
            Assert.That(Parse("--init", "--if-empty").UpgradeExisting, Is.False);
            Assert.That(Parse("--init", "--upgrade-existing").Errors, Is.Not.Empty);
            Assert.That(Parse("--upgrade", "--if-empty", "--upgrade-existing").Errors, Is.Not.Empty);
        }

        [Test]
        public void SslModeIsNoneOrPreferredOrRequiredAndUnsetByDefault()
        {
            Assert.That(Parse("--init", "--ssl-mode=required").SslMode, Is.EqualTo("Required"));
            Assert.That(Parse("--init", "--ssl-mode", "none").SslMode, Is.EqualTo("None"));
            Assert.That(Parse("--init").SslMode, Is.Null);
            Assert.That(Parse("--init", "--ssl-mode=sometimes").Errors, Has.Some.Contains("--ssl-mode is none, preferred or required"));
        }

        [Test]
        public void TheWindowsSetupGuideCommandLineWorks()
        {
            CommandLineOptions o = Parse("--init", "--type=core", "--host=localhost", "--schema=halcyon_grid", "--user=root", "--password=s3cret");

            Assert.That(o.Errors, Is.Empty);
            Assert.That(o.Operation, Is.EqualTo(DatabaseOperation.Init));
            Assert.That(o.Type, Is.EqualTo("core"));
            Assert.That(o.Host, Is.EqualTo("localhost"));
            Assert.That(o.Schema, Is.EqualTo("halcyon_grid"));
            Assert.That(o.User, Is.EqualTo("root"));
            Assert.That(o.Password, Is.EqualTo("s3cret"));
            Assert.That(o.Port, Is.Null);
        }

        [Test]
        public void TheWikiCommandLineWorks()
        {
            CommandLineOptions o = Parse("--init", "--type", "core", "-h", "10.0.2.10", "-u", "halcyon", "-p", "OperationPassword");

            Assert.That(o.Errors, Is.Empty);
            Assert.That(o.Type, Is.EqualTo("core"));
            Assert.That(o.Host, Is.EqualTo("10.0.2.10"));
            Assert.That(o.User, Is.EqualTo("halcyon"));
            Assert.That(o.Password, Is.EqualTo("OperationPassword"));
        }

        [TestCase("--host=db1")]
        [TestCase("--host:db1")]
        [TestCase("-host=db1")]
        [TestCase("/host:db1")]
        [TestCase("/host=db1")]
        [TestCase("-h=db1")]
        [TestCase("-hdb1")]
        public void AValueCanBeWrittenInEveryFormNDeskAccepted(string form)
        {
            CommandLineOptions o = Parse(form);

            Assert.That(o.Errors, Is.Empty);
            Assert.That(o.Host, Is.EqualTo("db1"));
        }

        [TestCase("--host", "db1")]
        [TestCase("-host", "db1")]
        [TestCase("/h", "db1")]
        public void AValueCanBeTheNextArgument(string name, string value)
        {
            CommandLineOptions o = Parse(name, value);

            Assert.That(o.Errors, Is.Empty);
            Assert.That(o.Host, Is.EqualTo("db1"));
        }

        [Test]
        public void ThePasswordMayBeBlankOrAbsent()
        {
            Assert.That(Parse("--password=").Password, Is.EqualTo(string.Empty));
            Assert.That(Parse("--init").Password, Is.Null);
        }

        [Test]
        public void AValueMayStartWithADash()
        {
            CommandLineOptions o = Parse("--password", "-x-y");

            Assert.That(o.Errors, Is.Empty);
            Assert.That(o.Password, Is.EqualTo("-x-y"));
        }

        [Test]
        public void AValueMayContainEqualsAndColon()
        {
            CommandLineOptions o = Parse("--password=a=b:c");

            Assert.That(o.Password, Is.EqualTo("a=b:c"));
        }

        [Test]
        public void TheTypeIsCaseInsensitive()
        {
            Assert.That(Parse("--type=CORE").Type, Is.EqualTo("core"));
        }

        [Test]
        public void ThePortIsOptionalAndChecked()
        {
            Assert.That(Parse("--port=3307").Port, Is.EqualTo(3307));
            Assert.That(Parse("--port", "0").Errors, Has.Count.EqualTo(1));
            Assert.That(Parse("--port=70000").Errors, Has.Count.EqualTo(1));
            Assert.That(Parse("--port=x").Errors, Has.Count.EqualTo(1));
        }

        [Test]
        public void HelpIsQuestionMarkOrHelp()
        {
            Assert.That(Parse("--help").Help, Is.True);
            Assert.That(Parse("-?").Help, Is.True);
            Assert.That(Parse("/?").Help, Is.True);
            Assert.That(Parse("--init").Help, Is.False);
        }

        [Test]
        public void AnUnknownOptionIsAnErrorNotSilentlyIgnored()
        {
            CommandLineOptions o = Parse("--init", "--passwrod=x");

            Assert.That(o.Errors, Has.Count.EqualTo(1));
            Assert.That(o.Errors[0], Does.Contain("--passwrod"));
        }

        [Test]
        public void AMissingValueIsAnError()
        {
            CommandLineOptions o = Parse("--init", "--host");

            Assert.That(o.Errors, Has.Count.EqualTo(1));
            Assert.That(o.Errors[0], Does.Contain("--host"));
        }

        [Test]
        public void AStrayArgumentIsAnError()
        {
            Assert.That(Parse("localhost").Errors, Has.Count.EqualTo(1));
            Assert.That(Parse("--").Errors, Has.Count.EqualTo(1));
        }

        [Test]
        public void AFlagTakesNoValue()
        {
            Assert.That(Parse("--init=yes").Errors, Has.Count.EqualTo(1));
        }

        [Test]
        public void TheAccessCommandsAreAnOperationOfTheirOwnAndKeepTheDatabaseUserApartFromTheAvatar()
        {
            CommandLineOptions apply = Parse("--access-apply", "administrator", "--account", "First Last", "--host", "db", "--user", "root");

            Assert.That(apply.Errors, Is.Empty);
            Assert.That(apply.Operation, Is.EqualTo(DatabaseOperation.Access));
            Assert.That(apply.AccessApply, Is.EqualTo("administrator"));
            Assert.That(apply.Account, Is.EqualTo("First Last"));
            Assert.That(apply.User, Is.EqualTo("root"), "--user is the database account");
            Assert.That(Parse("--access-show", "--account=A B").AccessShow, Is.True);
            Assert.That(Parse("--access-remove", "all").AccessRemove, Is.EqualTo("all"));
            Assert.That(Parse("--access-holders", "console:read").AccessHolders, Is.EqualTo("console:read"));
        }

        [Test]
        public void OneOperationPerRun()
        {
            Assert.That(Parse("--init", "--access-show").Errors, Has.Count.EqualTo(1));
            Assert.That(Parse("--access-show", "--access-grant", "auth:login").Errors, Has.Count.EqualTo(1));
            Assert.That(Parse("--upgrade", "--init").Errors, Has.Count.EqualTo(1));
        }
    }
}
