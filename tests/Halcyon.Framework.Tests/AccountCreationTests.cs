using System;
using System.Linq;
using System.Net;
using System.Reflection;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Names;
using Halcyon.Security;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The one function that makes an account (ADR 0051 decision 3.1, brief 123 item C1 stage 2): the body of <c>POST /v1/users</c> moved into the framework, called by the admin API, the console's <c>create user</c> and sign-up.
    /// Each way it can refuse is one outcome and costs no hash; a name is stored composed; sign-up's call cannot ask for the override of a reserved name or set an email.
    /// </summary>
    [TestFixture]
    public class AccountCreationTests
    {
        private const string Password = "a-good-password";

        private FakeAccountUsers m_users;
        private MemoryNameStore m_store;
        private Argon2idHasher m_hasher;

        [SetUp]
        public void Make()
        {
            m_users = new FakeAccountUsers();
            m_store = new MemoryNameStore();
            m_users.Names = new NameGuard(m_store, new NamePolicySettings { Mode = ConfusablesMode.Refuse });
            m_hasher = new Argon2idHasher();
            m_users.Passwords = new PasswordVerifier(m_hasher);
        }

        private AccountCreationResult Create(string first, string last = null, string password = Password, Action<AccountCreationRequestBuilder> more = null)
        {
            AccountCreationRequestBuilder b = new AccountCreationRequestBuilder { First = first, Last = last, Password = password };
            more?.Invoke(b);
            return AccountCreation.Create(m_users, b.Build());
        }

        /// <summary>Init-only properties are set in one expression: the tests adjust a builder.</summary>
        private sealed class AccountCreationRequestBuilder
        {
            public string First, Last, Password, Email;
            public uint? RegionX, RegionY;
            public bool AllowReserved, Lenient;
            public LoginGate Gate;
            public IPAddress Address;

            public AccountCreationRequest Build()
            {
                return new AccountCreationRequest
                {
                    FirstName = First, LastName = Last, Password = Password, Email = Email, RegionX = RegionX, RegionY = RegionY,
                    AllowReservedName = AllowReserved, Lenient = Lenient, Gate = Gate, Address = Address,
                };
            }
        }

        private void AssertNoHashAndNoAccount()
        {
            Assert.That(m_hasher.Computations, Is.EqualTo(0), "a refusal costs no hash");
            Assert.That(m_users.Calls, Is.Empty, "and makes no account");
        }

        [Test]
        public void AnAccountIsMadeWithTheDefaultsAndTheNameAsStored()
        {
            AccountCreationResult result = Create("Alice", "Jones");

            Assert.That(result.Outcome, Is.EqualTo(AccountCreationOutcome.Created));
            Assert.That(result.Created, Is.True);
            Assert.That(result.Id, Is.Not.EqualTo(UUID.Zero));
            Assert.That((result.FirstName, result.LastName), Is.EqualTo(("Alice", "Jones")));
            Assert.That(result.InventoryCreated, Is.True);
            FakeAccountUsers.Call call = m_users.Calls.Single();
            Assert.That((call.RegionX, call.RegionY, call.Email, call.AllowReservedName), Is.EqualTo((AccountRules.DefaultStartRegion, AccountRules.DefaultStartRegion, "", false)));
            Assert.That(m_hasher.Computations, Is.EqualTo(1), "one hash, the new password's");
        }

        [Test]
        public void ADecomposedNameIsStoredComposed()
        {
            AccountCreationResult result = Create("José", "Müller");

            Assert.That(result.Created, Is.True);
            Assert.That(result.FirstName, Is.EqualTo("José"));
            Assert.That(result.LastName, Is.EqualTo("Müller"));
            Assert.That(m_users.Calls.Single().FirstName, Is.EqualTo("José"));
        }

        [Test]
        public void ANameInANonLatinScriptIsMade()
        {
            Assert.That(Create("田中", "太郎").Created, Is.True);
            Assert.That(Create("Алексей", "Петров").Created, Is.True);
        }

        [TestCase(null)]
        [TestCase("")]
        public void NoLastNameIsASingleNameAccountStoredAsResident(string last)
        {
            AccountCreationResult result = Create("Bob", last);

            Assert.That(result.Created, Is.True);
            Assert.That(result.LastName, Is.EqualTo(AccountRules.SingleNameLastName));
            Assert.That(m_users.Calls.Single().LastName, Is.EqualTo("Resident"));
        }

        [TestCase("")]
        [TestCase("A B")]
        [TestCase("A.B")]
        [TestCase("A:B")]
        [TestCase("Al\u0007ice")]
        public void ABadFirstNameIsRefusedBeforeAnythingElse(string first)
        {
            AccountCreationResult result = Create(first, "Jones", password: "x");

            Assert.That(result.Outcome, Is.EqualTo(AccountCreationOutcome.BadFirstName), "the name is checked before the password");
            AssertNoHashAndNoAccount();
        }

        [Test]
        public void ANullAndATooLongFirstNameAreBad()
        {
            Assert.That(Create(null, "Jones").Outcome, Is.EqualTo(AccountCreationOutcome.BadFirstName));
            Assert.That(Create(new string('a', AccountRules.MaxNameLength + 1), "Jones").Outcome, Is.EqualTo(AccountCreationOutcome.BadFirstName));
            AssertNoHashAndNoAccount();
        }

        [TestCase("A B")]
        [TestCase("A:B")]
        [TestCase("\u0001")]
        public void ABadLastNameIsRefused(string last)
        {
            Assert.That(Create("Alice", last).Outcome, Is.EqualTo(AccountCreationOutcome.BadLastName));
            AssertNoHashAndNoAccount();
        }

        [TestCase("resident")]
        [TestCase("RESIDENT")]
        [TestCase("Rеsident")]
        public void ALookAlikeOfTheSingleNamePlaceholderIsABadLastName(string last)
        {
            Assert.That(Create("Alice", last).Outcome, Is.EqualTo(AccountCreationOutcome.BadLastName));
            AssertNoHashAndNoAccount();
        }

        [Test]
        public void ALastNameMayHoldADotAndTheExactPlaceholderIsFine()
        {
            Assert.That(Create("Alice", "Jo.nes").Created, Is.True);
            Assert.That(Create("Carol", "Resident").Created, Is.True);
        }

        [TestCase("")]
        [TestCase("short")]
        [TestCase("seven77")]
        [TestCase("has a \u0007 control")]
        public void ABadPasswordIsRefusedBeforeAHashIsPaidFor(string password)
        {
            Assert.That(Create("Alice", "Jones", password).Outcome, Is.EqualTo(AccountCreationOutcome.BadPassword));
            Assert.That(Create("Alice", "Jones", new string('p', AccountRules.MaxPasswordLength + 1)).Outcome, Is.EqualTo(AccountCreationOutcome.BadPassword));
            AssertNoHashAndNoAccount();
        }

        [Test]
        public void TheConsolesLenientCallTakesAnyPasswordEmailAndRegionButStillHoldsTheNames()
        {
            Assert.That(Create("Alice", "Jones", "x", b => { b.Lenient = true; b.Email = "not an address"; b.RegionX = uint.MaxValue; }).Created, Is.True);
            Assert.That(Create("A B", "Jones", "x", b => b.Lenient = true).Outcome, Is.EqualTo(AccountCreationOutcome.BadFirstName));
        }

        [Test]
        public void AnEmailAndAStartRegionAreCheckedAndPassedOn()
        {
            Assert.That(Create("Alice", "Jones", more: b => b.Email = "not an address").Outcome, Is.EqualTo(AccountCreationOutcome.BadEmail));
            Assert.That(Create("Alice", "Jones", more: b => b.RegionX = AccountRules.MaxRegionCoordinate + 1).Outcome, Is.EqualTo(AccountCreationOutcome.BadStartRegion));
            AssertNoHashAndNoAccount();

            Assert.That(Create("Alice", "Jones", more: b => { b.Email = "a@example.org"; b.RegionX = 5; b.RegionY = 7; }).Created, Is.True);
            Assert.That((m_users.Calls.Single().Email, m_users.Calls.Single().RegionX, m_users.Calls.Single().RegionY), Is.EqualTo(("a@example.org", 5u, 7u)));
        }

        [Test]
        public void ANameInUseIsRefusedWhateverItsCaseAndNoHashIsPaidFor()
        {
            m_users.Taken.Add(FakeAccountUsers.Key("Alice", "Jones"));

            Assert.That(Create("Alice", "Jones").Outcome, Is.EqualTo(AccountCreationOutcome.NameInUse));
            AssertNoHashAndNoAccount();
        }

        [Test]
        public void ALookAlikeOfAnAccountsNameIsUnavailableAndOverrideNeverLetsItThrough()
        {
            m_users.Names.Admit(NameSet.Account, AccountRules.CanonicalUserName("Alice", "Jones"), Guid.NewGuid().ToString());

            Assert.That(Create("Alіce", "Jones").Outcome, Is.EqualTo(AccountCreationOutcome.NameUnavailable), "a Cyrillic i");
            Assert.That(Create("Alіce", "Jones", more: b => b.AllowReserved = true).Outcome, Is.EqualTo(AccountCreationOutcome.NameUnavailable));
            AssertNoHashAndNoAccount();
        }

        [Test]
        public void AReservedNameIsUnavailableUnlessTheCallerHoldsTheOverride()
        {
            m_store.AddPattern("*cosmic*", Guid.Empty, out _);

            Assert.That(Create("Cosmicbob", "Jones").Outcome, Is.EqualTo(AccountCreationOutcome.NameUnavailable));
            AssertNoHashAndNoAccount();

            AccountCreationResult overridden = Create("Cosmicbob", "Jones", more: b => b.AllowReserved = true);
            Assert.That(overridden.Created, Is.True);
            Assert.That(overridden.ReservedNameOverridden, Is.True, "the caller audits it");
            Assert.That(m_users.Calls.Single().AllowReservedName, Is.True);
        }

        [Test]
        public void TheOverrideOfACallerThatDoesNotNeedItIsNotReportedAsUsed()
        {
            Assert.That(Create("Alice", "Jones", more: b => b.AllowReserved = true).ReservedNameOverridden, Is.False);
        }

        [Test]
        public void AFullGateIsBusyAndTheAddressOverItsShareIsToldApart()
        {
            LoginGate gate = new LoginGate(2, 1);
            IPAddress address = IPAddress.Parse("203.0.113.7");
            using (IDisposable held = gate.TryEnter(address, out _))
            {
                AccountCreationResult share = Create("Alice", "Jones", more: b => { b.Gate = gate; b.Address = address; });
                Assert.That((share.Outcome, share.GateRefusal), Is.EqualTo((AccountCreationOutcome.Busy, GateRefusal.AddressShare)));
            }

            using (IDisposable one = gate.TryEnter(IPAddress.Parse("203.0.113.8"), out _))
            using (IDisposable two = gate.TryEnter(IPAddress.Parse("203.0.113.9"), out _))
            {
                AccountCreationResult full = Create("Alice", "Jones", more: b => { b.Gate = gate; b.Address = IPAddress.Parse("203.0.113.10"); });
                Assert.That((full.Outcome, full.GateRefusal), Is.EqualTo((AccountCreationOutcome.Busy, GateRefusal.Full)));
            }
            AssertNoHashAndNoAccount();
        }

        [Test]
        public void TheSlotIsGivenBackWhenTheAccountIsMadeAndWhenItFails()
        {
            LoginGate gate = new LoginGate(1);

            Assert.That(Create("Alice", "Jones", more: b => b.Gate = gate).Created, Is.True);
            Assert.That(gate.InUse, Is.EqualTo(0));

            m_users.Throw = true;
            Assert.That(Create("Bob", "Jones", more: b => b.Gate = gate).Outcome, Is.EqualTo(AccountCreationOutcome.Failed));
            Assert.That(gate.InUse, Is.EqualTo(0));
        }

        [Test]
        public void ALostRaceForALookAlikeIsUnavailableAndALostRaceForTheNameItselfIsInUse()
        {
            m_users.LoseTheRaceWith = NameVerdict.Lookalike;
            Assert.That(Create("Alice", "Jones").Outcome, Is.EqualTo(AccountCreationOutcome.NameUnavailable), "the check passed and the claim lost");

            m_users.LoseTheRaceWith = NameVerdict.Allowed;
            m_users.FailToStore = true;
            m_users.NameAppearsMeanwhile = true;
            Assert.That(Create("Bob", "Jones").Outcome, Is.EqualTo(AccountCreationOutcome.NameInUse));
        }

        [Test]
        public void AFailedStoreIsFailedAndNeverQuotesWhatWasTyped()
        {
            m_users.FailToStore = true;
            Assert.That(Create("Alice", "Jones").Outcome, Is.EqualTo(AccountCreationOutcome.Failed));

            m_users.FailToStore = false;
            m_users.Throw = true;
            using (Halcyon.Framework.Tests.Health.LogCapture log = new Halcyon.Framework.Tests.Health.LogCapture(log4net.Core.Level.All))
            {
                Assert.That(Create("Carol", "Smithers", password: "typed-password-1").Outcome, Is.EqualTo(AccountCreationOutcome.Failed));
                string all = string.Join("\n", log.Events.Select(e => e.RenderedMessage + e.ExceptionObject));
                Assert.That(all, Does.Not.Contain("Carol").And.Not.Contain("Smithers").And.Not.Contain("typed-password-1"));
            }
        }

        [Test]
        public void AnAccountWhoseInventoryCouldNotBeMadeIsStillCreated()
        {
            m_users.InventoryCreated = false;

            AccountCreationResult result = Create("Alice", "Jones");

            Assert.That(result.Created, Is.True);
            Assert.That(result.InventoryCreated, Is.False);
        }

        // Sign-up

        [Test]
        public void SignUpsCallHasNoWayToAskForTheOverrideOrToSetAnEmailOrARegionOrALevel()
        {
            MethodInfo method = typeof(AccountCreation).GetMethod(nameof(AccountCreation.CreateForSignUp));

            string[] names = method.GetParameters().Select(p => p.Name.ToLowerInvariant()).ToArray();

            Assert.That(names, Is.EqualTo(new[] { "users", "firstname", "lastname", "password", "gate", "address" }));
        }

        [Test]
        public void SignUpMakesTheDefaultAccountAndNeverTheOverride()
        {
            m_store.AddPattern("*cosmic*", Guid.Empty, out _);

            Assert.That(AccountCreation.CreateForSignUp(m_users, "Cosmicbob", "Jones", Password, null, null).Outcome, Is.EqualTo(AccountCreationOutcome.NameUnavailable));
            AssertNoHashAndNoAccount();

            AccountCreationResult made = AccountCreation.CreateForSignUp(m_users, "Alice", null, Password, new LoginGate(2), IPAddress.Parse("203.0.113.7"));
            Assert.That(made.Created, Is.True);
            Assert.That(made.LastName, Is.EqualTo("Resident"));
            FakeAccountUsers.Call call = m_users.Calls.Single();
            Assert.That((call.Email, call.AllowReservedName, call.RegionX, call.RegionY), Is.EqualTo(("", false, AccountRules.DefaultStartRegion, AccountRules.DefaultStartRegion)));
        }

        [Test]
        public void SignUpHoldsThePasswordRuleAndIsNeverLenient()
        {
            Assert.That(AccountCreation.CreateForSignUp(m_users, "Alice", "Jones", "short", null, null).Outcome, Is.EqualTo(AccountCreationOutcome.BadPassword));
            AssertNoHashAndNoAccount();
        }
    }
}
