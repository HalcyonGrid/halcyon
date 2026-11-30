using System;
using System.Linq;
using System.Text;
using Halcyon.Configuration;
using Halcyon.Region.CoreModules.Avatar.Currency;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// <c>[Economy] CurrencyAccount</c> takes an account's id or its name (handoff brief 118): a value that parses as a UUID is the id (never looked up by name), anything else is the account's name as
    /// the grid shows it (<c>First Last</c>, <c>first.last</c> or <c>First</c> for a single-name account, Unicode as stored) and is resolved once, when the module loads, to the id through the
    /// <c>users</c> table the economy already reads. A name that finds no account, or more than one, or a lookup that failed, leaves the fee account unresolved: nothing priced is charged, never a fall back to
    /// the default id. After that every payer uses the one resolved <c>CurrencyAccountID</c>. The statements run against <see cref="EconomyLedger"/>.
    /// </summary>
    [TestFixture]
    public class AvatarCurrencyAccountSettingTests
    {
        private const string Setting = "[Economy] CurrencyAccount";

        private Scene m_scene;
        private EconomyLedger m_ledger;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19121, 1000, 1000);
            m_ledger = new EconomyLedger();
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private static string U(params int[] codePoints)
        {
            return string.Concat(codePoints.Select(char.ConvertFromUtf32));
        }

        private AvatarCurrency Module(string account, bool withDatabase = true, int priceUpload = 5)
        {
            ConfigSource config = new ConfigSource();
            IConfig economy = config.AddConfig("Economy");
            economy.Set("PriceUpload", priceUpload);
            economy.Set("PriceGroupCreate", priceUpload);
            if (account != null)
                economy.Set("CurrencyAccount", account);
            AvatarCurrency currency = new AvatarCurrency();
            currency.Initialize(m_scene, config);
            if (withDatabase)
                currency.UseEconomyDatabase(m_ledger.Open);    // the module has its database: it resolves a name now, as Initialize does with a connection string
            return currency;
        }

        private UUID Account(string first, string last, long balance = 0)
        {
            UUID id = UUID.Random();
            m_ledger.Seed(id, balance);
            m_ledger.AddUser(id, first, last);
            return id;
        }

        private UUID Payer(long balance)
        {
            UUID id = UUID.Random();
            m_ledger.Seed(id, balance);
            return id;
        }

        // ---------------------------------------------------------------- the id, as before

        [Test]
        public void NoSettingIsTheDefaultIdAndNothingIsLookedUp()
        {
            AvatarCurrency currency = Module(null);

            Assert.That(currency.CurrencyAccountID, Is.EqualTo(AvatarCurrency.DEFAULT_CURRENCY_ACCOUNT_ID));
            Assert.That(m_ledger.NameLookups, Is.EqualTo(0));
        }

        [Test]
        public void AnIdIsTheAccountWithNoLookup()
        {
            UUID bank = Account("Bank", "Account");

            AvatarCurrency currency = Module(bank.ToString());

            Assert.That(currency.CurrencyAccountID, Is.EqualTo(bank));
            Assert.That(m_ledger.NameLookups, Is.EqualTo(0), "an id is never looked up as a name");
        }

        [Test]
        public void AnIdWithSpacesAroundItStillIsTheId()
        {
            UUID bank = Account("Bank", "Account");

            Assert.That(Module("  " + bank + "  ").CurrencyAccountID, Is.EqualTo(bank));
        }

        [Test]
        public void AValueThatParsesAsAnIdIsTheIdEvenWhenAnAccountHasThatNameForItsName()
        {
            UUID shown = UUID.Random();
            Account(shown.ToString(), "Resident");     // a single-name account whose first name looks like an id: the id wins, as the setting says

            AvatarCurrency currency = Module(shown.ToString());

            Assert.That(currency.CurrencyAccountID, Is.EqualTo(shown));
            Assert.That(m_ledger.NameLookups, Is.EqualTo(0));
        }

        // ---------------------------------------------------------------- a name

        [TestCase("Bank Account")]
        [TestCase("bank.account")]
        [TestCase("BANK ACCOUNT")]
        public void ANameAsTheGridShowsItIsResolvedToTheAccountsId(string value)
        {
            UUID bank = Account("Bank", "Account");
            Account("Bank", "Other");

            AvatarCurrency currency = Module(value);

            Assert.That(currency.CurrencyAccountID, Is.EqualTo(bank));
            Assert.That(m_ledger.NameLookups, Is.EqualTo(1));
        }

        [Test]
        public void ASingleNameAccountIsFoundByItsFirstNameAlone()
        {
            UUID treasury = Account("Treasury", "Resident");

            Assert.That(Module("Treasury").CurrencyAccountID, Is.EqualTo(treasury));
        }

        [Test]
        public void AUnicodeNameIsFoundWhateverComposesItAndAUnicodeSingleNameToo()
        {
            string han = U(0x738B, 0x5C0F, 0x660E);
            UUID hanId = Account(han, "Resident");
            Assert.That(Module(han).CurrencyAccountID, Is.EqualTo(hanId), "a Han single name");

            m_ledger = new EconomyLedger();
            string composed = "Caf" + U(0xE9);                        // stored composed
            UUID cafe = Account(composed, U(0x42B));                    // last name a Cyrillic letter
            string decomposed = "Cafe" + U(0x301) + "." + U(0x42B);     // a viewer or a file may spell it decomposed
            Assert.That(Module(decomposed).CurrencyAccountID, Is.EqualTo(cafe), "decomposed text finds the composed name");
        }

        [Test]
        public void ThePaymentsOfEveryPayerGoToTheAccountTheNameResolvedTo()
        {
            UUID bank = Account("Bank", "Account");
            m_ledger.Seed(AvatarCurrency.DEFAULT_CURRENCY_ACCOUNT_ID, 0);
            AvatarCurrency currency = Module("Bank Account");
            UUID payer = Payer(100);

            Assert.That(currency.ApplyUploadCharge(payer), Is.True);
            Assert.That(currency.ApplyGroupCreationCharge(payer), Is.True);
            UUID charge = currency.ApplyCharge(payer, 1101, 7, "upload");
            Assert.That(charge, Is.Not.EqualTo(UUID.Zero));
            Assert.That(currency.RefundCharge(payer, 3, "refund"), Is.True);

            Assert.That(m_ledger.BalanceOf(bank), Is.EqualTo(5 + 5 + 7 - 3), "fees in, the refund out, all through the one resolved account");
            Assert.That(m_ledger.BalanceOf(AvatarCurrency.DEFAULT_CURRENCY_ACCOUNT_ID), Is.EqualTo(0), "never the default id");
            Assert.That(m_ledger.Moved.Select(r => r.Source == bank || r.Dest == bank).All(b => b), Is.True);
        }

        [Test]
        public void TheNameIsLookedUpOnceAtStartNeverPerPayment()
        {
            Account("Bank", "Account");
            AvatarCurrency currency = Module("Bank Account");
            UUID payer = Payer(1000);
            m_ledger.ClearLog();

            for (int i = 0; i < 6; i++)
                Assert.That(currency.ApplyUploadCharge(payer), Is.True);
            currency.UseEconomyDatabase(m_ledger.Open);   // the module loads again (another region of the process): nothing is looked up again

            Assert.That(m_ledger.NameLookups, Is.EqualTo(1));
            Assert.That(m_ledger.Log.Count(l => l.Contains("username")), Is.EqualTo(0), "no statement after the first one asks for a name");
        }

        // ---------------------------------------------------------------- a name that does not give one account

        [Test]
        public void ANameThatFindsNoAccountLeavesTheFeeAccountUnresolvedWithOneErrorNamingTheSettingAndTheValueOnly()
        {
            Account("Someone", "Else", 50);
            m_ledger.Seed(AvatarCurrency.DEFAULT_CURRENCY_ACCOUNT_ID, 0);

            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Error))
            {
                AvatarCurrency currency = Module("Nobody Here");

                string[] errors = log.Messages.Where(m => m.Contains("[CURRENCY]")).ToArray();
                Assert.That(errors.Length, Is.EqualTo(1), string.Join("\n", log.Messages));
                Assert.That(errors[0], Does.Contain(Setting).And.Contain("Nobody Here"));
                Assert.That(errors[0], Does.Not.Contain(AvatarCurrency.DEFAULT_CURRENCY_ACCOUNT_ID.ToString()), "no other data");
                Assert.That(currency.CurrencyAccountID, Is.EqualTo(UUID.Zero), "unresolved: never the default id");
            }
        }

        [Test]
        public void AnUnresolvedFeeAccountRefusesEveryChargeAndRefundAndTheDefaultAccountIsNeverUsed()
        {
            m_ledger.Seed(AvatarCurrency.DEFAULT_CURRENCY_ACCOUNT_ID, 0);    // the default account exists: a fall back would work, so it must not happen
            AvatarCurrency currency = Module("Nobody Here");
            UUID payer = Payer(100);

            Assert.That(currency.ApplyUploadCharge(payer), Is.False, "a priced upload is refused");
            Assert.That(currency.ApplyMeshUploadCharge(payer, 1, 1), Is.False);
            Assert.That(currency.ApplyGroupCreationCharge(payer), Is.False, "a priced group creation is refused");
            Assert.That(currency.ApplyCharge(payer, 1101, 5, "x"), Is.EqualTo(UUID.Zero));
            Assert.That(currency.RefundCharge(payer, 5, "x"), Is.False);
            Assert.That(currency.Transfer(payer, currency.CurrencyAccountID, 5, 1101, "classified").Outcome, Is.EqualTo(AvatarCurrency.MoneyMoveOutcome.InvalidParty), "as when the fee account does not exist");

            Assert.That(m_ledger.Moved, Is.Empty, "nothing moved, nothing delivered free");
            Assert.That(m_ledger.BalanceOf(payer), Is.EqualTo(100));
            Assert.That(m_ledger.BalanceOf(AvatarCurrency.DEFAULT_CURRENCY_ACCOUNT_ID), Is.EqualTo(0));
        }

        [Test]
        public void ANameThatFindsMoreThanOneAccountIsRefusedWithOneError()
        {
            // not reachable with the stock schema (users has a unique key on the name under the same collation), so this is the defence for a database that lost the key: two rows for one name
            Account("Bank", "Account");
            Account("bank", "account");

            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Error))
            {
                AvatarCurrency currency = Module("Bank Account");

                string[] errors = log.Messages.Where(m => m.Contains("[CURRENCY]")).ToArray();
                Assert.That(errors.Length, Is.EqualTo(1), string.Join("\n", log.Messages));
                Assert.That(errors[0], Does.Contain(Setting).And.Contain("Bank Account").And.Contain("more than one"));
                Assert.That(currency.CurrencyAccountID, Is.EqualTo(UUID.Zero));
            }

            // and the same refusal stands: nothing is charged
            AvatarCurrency again = Module("Bank Account");
            Assert.That(again.ApplyUploadCharge(Payer(100)), Is.False);
        }

        [Test]
        public void ALookupThatFailedIsLoggedByTheTypeOfItsExceptionAndTriedAgainWhenTheModuleLoadsAgain()
        {
            Account("Bank", "Account");
            m_ledger.FailNameLookups = 1;

            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Error))
            {
                AvatarCurrency currency = Module("Bank Account");

                Assert.That(currency.CurrencyAccountID, Is.EqualTo(UUID.Zero), "unresolved while the lookup fails");
                string[] errors = log.Messages.Where(m => m.Contains("[CURRENCY]")).ToArray();
                Assert.That(errors.Length, Is.EqualTo(1));
                Assert.That(errors[0], Does.Contain(Setting).And.Contain("InvalidOperationException").And.Not.Contain("the database is not there"), "the type only: a message can carry a statement");
                Assert.That(currency.ApplyUploadCharge(Payer(100)), Is.False);

                currency.UseEconomyDatabase(m_ledger.Open);   // the database is back: the next load resolves it
                Assert.That(currency.CurrencyAccountID, Is.Not.EqualTo(UUID.Zero));
                Assert.That(m_ledger.NameLookups, Is.EqualTo(2));
            }
        }

        [Test]
        public void ANameWithNoEconomyDatabaseResolvesNothingAndLogsNoError()
        {
            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Error))
            {
                AvatarCurrency currency = Module("Bank Account", withDatabase: false);

                Assert.That(currency.CurrencyAccountID, Is.EqualTo(UUID.Zero));
                Assert.That(log.Messages.Where(m => m.Contains("[CURRENCY]")), Is.Empty, "no economy database: no economy, nothing to charge, nothing to complain of");
            }
        }

        [Test]
        public void AnUnpairedSurrogateIsNoAccountsNameAndIsNeverSentToTheDatabase()
        {
            AvatarCurrency currency = Module("Bank" + char.ConvertFromUtf32(0x1F600).Substring(0, 1));

            Assert.That(currency.CurrencyAccountID, Is.EqualTo(UUID.Zero));
            Assert.That(m_ledger.NameLookups, Is.EqualTo(0));
        }

        [Test]
        public void TheIdAssignedByATestIsTheResolvedOneAndNothingLooksItUp()
        {
            AvatarCurrency currency = Module("Bank Account");
            UUID id = Account("Other", "Account");
            currency.CurrencyAccountID = id;

            Assert.That(currency.CurrencyAccountID, Is.EqualTo(id));
            currency.UseEconomyDatabase(m_ledger.Open);
            Assert.That(currency.CurrencyAccountID, Is.EqualTo(id), "a settled account is not looked up again");
        }

        [Test]
        public void TheSamplesNameFormsAreOneWordEachSoTheLookupReadsOnlyTheFirstSpaceOrDot()
        {
            // "Mary Ann.Smith" is first name Mary, last name "Ann.Smith" (a first name holds no dot): the same reading llRequestUserKey gives
            UUID id = Account("Mary", "Ann.Smith");
            Assert.That(Module("Mary Ann.Smith").CurrencyAccountID, Is.EqualTo(id));
            Assert.That(Module("mary.ann.smith").CurrencyAccountID, Is.EqualTo(id));
        }
    }
}
