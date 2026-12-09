using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using MySqlConnector;
using NUnit.Framework;
using Halcyon.Framework;
using XmlRpcCore;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The terms dialog of a viewer against a real user server (ADR 0051 decisions 8 and 13, brief 123 item C2): with <c>[Terms] require</c> holding <c>login</c> a right password with <c>agree_to_tos</c> false is answered
    /// <c>login</c> false and <c>reason</c> <c>tos</c> with the address of the terms page and nothing is recorded; the viewer's Agree button sends the login again with the field true, the login succeeds and one row is recorded
    /// with <c>via</c> 2; the next login is not asked. LibreMetaverse's client does not send <c>agree_to_tos</c> and cannot send it false, so the calls are two raw <c>login_to_simulator</c> calls (the way
    /// <see cref="ViewerSession.RawLogin"/> sends one), to a second copy of the user server that has the setting: the shared copy of the world asks nobody, as 10.0 did.
    /// </summary>
    [TestFixture]
    public class TermsLoginTests
    {
        private const string Version = "viewer-test-1";

        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private static Hashtable Answer(string raw)
        {
            XmlRpcResponse answer = XmlRpcWire.DeserializeResponse(raw);
            Assert.That(answer.IsFault, Is.False, raw);
            return (Hashtable)answer.Value;
        }

        private static List<(string Version, int Via)> Rows(ViewerAccount account)
        {
            List<(string, int)> rows = new List<(string, int)>();
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT version, via FROM account_terms WHERE user_id = @id", connection))
                {
                    command.Parameters.AddWithValue("@id", account.Id.ToString());
                    using (MySqlDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                            rows.Add((reader.GetString(0), reader.GetInt32(1)));
                    }
                }
            }
            return rows;
        }

        [Test]
        public async Task ARightPasswordWithoutAgreementIsAskedForTheTermsAndAgreeingLogsInAndIsRecordedOnce()
        {
            string uri = await World.StartOtherUserServer(new Dictionary<string, string>
            {
                ["HALCYON__TERMS__REQUIRE"] = "login",
                ["HALCYON__TERMS__VERSION"] = Version,
                ["HALCYON__GRIDPAGES__PUBLIC_URL"] = "https://grid.example",
            });
            ViewerAccount account = await World.CreateAccount();
            Assert.That(Rows(account), Is.Empty, "an account an operator made has accepted nothing");

            // The dialog's first attempt: the field is false.
            string refused = await ViewerSession.RawLogin(World, account, extraFields: new Dictionary<string, object> { ["agree_to_tos"] = false }, loginUri: uri);
            Hashtable answer = Answer(refused);

            Assert.That(answer["login"], Is.EqualTo("false"), refused);
            Assert.That(answer["reason"], Is.EqualTo("tos"), refused);
            Assert.That((string)answer["message"], Is.EqualTo("https://grid.example/terms#http://"), "the viewer opens the message as an address only when it holds http://");
            Assert.That(Rows(account), Is.Empty, "nothing is recorded by a refusal");

            // The Agree button: the same login with the field true.
            string agreed = await ViewerSession.RawLogin(World, account, extraFields: new Dictionary<string, object> { ["agree_to_tos"] = true }, loginUri: uri);

            Assert.That(Answer(agreed)["login"], Is.EqualTo("true"), agreed);
            Assert.That(Rows(account), Is.EqualTo(new[] { (Version, 2) }), "one row, the way the login gave");

            // The next login is not asked: the field is false again and the answer is not a tos one.
            string again = await ViewerSession.RawLogin(World, account, extraFields: new Dictionary<string, object> { ["agree_to_tos"] = false }, loginUri: uri);
            Assert.That(Answer(again)["reason"], Is.Not.EqualTo("tos"), again);
            Assert.That(Rows(account), Has.Count.EqualTo(1));
        }

        [Test]
        public async Task TheSharedUserServerThatAsksNothingLogsInWithAgreementFalseAndRecordsNothing()
        {
            ViewerAccount account = await World.CreateAccount();

            string raw = await ViewerSession.RawLogin(World, account, extraFields: new Dictionary<string, object> { ["agree_to_tos"] = false });

            Assert.That(Answer(raw)["login"], Is.EqualTo("true"), raw);
            Assert.That(Rows(account), Is.Empty);
        }
    }
}
