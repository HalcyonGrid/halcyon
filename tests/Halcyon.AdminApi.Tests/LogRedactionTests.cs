using System;
using System.Diagnostics;
using System.Linq;
using Halcyon.AdminApi.Diagnostics;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The redaction rule of the log stream (ADR 0037, brief 43 stage 4): a line is cleaned <b>before</b> it is kept or sent, so no secret is ever in the stream's scrollback.
    /// Each case is a hostile line: what a careless log statement, an exception message or a hand-made line could carry. The rule is about shapes (a capability's path, a bearer
    /// token, a token-sized blob, a secret-named key and its value, a connection string, a password hash, an email address, a private key); it cannot know a secret that has no shape,
    /// which is why the code also never logs one.
    /// </summary>
    [TestFixture]
    public sealed class LogRedactionTests
    {
        private const string Token = "AbCdEfGhIjKlMnOpQrStUvWxYz0123456789-_AbCdEfGhIjKlMnOpQrStUvWxYz0123";

        /// <summary>A line and the pieces of it that must not survive.</summary>
        private static readonly (string Line, string[] Secrets)[] Hostile =
        {
            ("Handler registered: POST http://sim.example.org:9000/CAPS/0a1b2c3d-1111-2222-3333-444455556666/ for Plaza", new[] { "0a1b2c3d-1111-2222-3333-444455556666" }),
            ("Request /CAPS/HTT/ADDCAP/s3cr3tAddCapToken/GetTexture/4f4f4f4f-aaaa-bbbb-cccc-dddddddddddd failed", new[] { "s3cr3tAddCapToken", "4f4f4f4f-aaaa-bbbb-cccc-dddddddddddd" }),
            ("seed at https://grid.example.org/caps/CAPS/EQG/5e5e5e5e-1234-1234-1234-123412341234/ (queue)", new[] { "5e5e5e5e-1234-1234-1234-123412341234" }),
            ("%2FCAPS%2FINV%2Fcap7777%2Fname encoded", new[] { "cap7777" }),
            ("script url http://sim.example.org:9000/lslhttp/6b6b6b6b-1111-1111-1111-111111111111/ and https://sim.example.org/lslhttps/7c7c7c7c-2222-2222-2222-222222222222/x", new[] { "6b6b6b6b-1111-1111-1111-111111111111", "7c7c7c7c-2222-2222-2222-222222222222" }),
            ("POST /offline-hook/hookSecret99/SaveMessage/ 200", new[] { "hookSecret99" }),
            ("Authorization: Bearer " + Token + " from 10.0.0.1", new[] { Token }),
            ("sent header authorization=Basic dXNlcjpodW50ZXIy to peer", new[] { "dXNlcjpodW50ZXIy" }),
            ("the token was " + Token + " and it was refused", new[] { Token }),
            ("jwt eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTYifQ.c2lnbmF0dXJlMTIz accepted", new[] { "eyJhbGciOiJIUzI1NiJ9", "c2lnbmF0dXJlMTIz" }),
            ("Server=db.internal;Database=halcyon;Uid=halcyon;Pwd=hunter2hunter2;", new[] { "hunter2hunter2", "db.internal", "Uid=halcyon" }),
            ("connecting: Data Source=10.1.2.3,3306; User Id=app; Password=p@ss w0rd!", new[] { "p@ss w0rd!", "10.1.2.3", "User Id=app" }),
            ("store opened redis://default:valkeySecret@valkey.internal:6379/0", new[] { "valkeySecret", "default:" }),
            ("mysql://halcyon:dbpw123@db:3306/halcyon unreachable", new[] { "dbpw123" }),
            ("shared store host:6379,password=redisPw456,ssl=true", new[] { "redisPw456" }),
            ("{\"user\":\"a\",\"password\":\"jsonPw789\",\"x\":1}", new[] { "jsonPw789" }),
            ("settings: connectionString = \"Server=a;Database=b;Uid=c;Pwd=d1d1d1\"", new[] { "d1d1d1", "Uid=c" }),
            ("GET /v1/thing?token=queryTok123&x=1 refused", new[] { "queryTok123" }),
            ("PASSWORD=UPPERpw  Pwd = spacedPw", new[] { "UPPERpw", "spacedPw" }),
            ("api_key: abc-key-value-1 and client-secret=sec-value-2", new[] { "abc-key-value-1", "sec-value-2" }),
            ("stored $argon2id$v=19$m=65536,t=3,p=4$c2FsdHNhbHRzYWx0$aGFzaGhhc2hoYXNoaGFzaA for the account", new[] { "c2FsdHNhbHRzYWx0", "aGFzaGhhc2hoYXNoaGFzaA" }),
            ("row passwordHash=5f4dcc3b5aa765d61d8327deb882cf99 salt=ab12cd34", new[] { "5f4dcc3b5aa765d61d8327deb882cf99", "ab12cd34" }),
            ("sha 9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08 computed", new[] { "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08" }),
            ("account first.last+tag@sub.example.co.uk and plain@example.com were mailed", new[] { "first.last+tag@sub.example.co.uk", "plain@example.com" }),
            ("ssh://deploy@host.example.org/repo", new[] { "deploy@" }),
            ("key -----BEGIN PRIVATE KEY-----\nMIIEvQIBADANBgkqhkiG9w0BAQEFAASC\n-----END PRIVATE KEY----- done", new[] { "MIIEvQIBADANBgkqhkiG9w0BAQEFAASC" }),
            ("first line is fine\n   at Some.Trace() in token=stackTok1 and /CAPS/abc12345/ second line", new[] { "stackTok1", "abc12345" }),
            ("Authorization: bearer: " + Token + " from 10.0.0.1", new[] { Token }),
            ("sent Bearer:" + Token + " to peer", new[] { Token }),
            ("Authorization: Digest username=\"admin\", realm=\"halcyon\", nonce=\"abc123nonce\", uri=\"/v1/x\", response=\"deadbeefcafe0123\" accepted", new[] { "deadbeefcafe0123", "admin", "abc123nonce" }),
            ("authorization=digest username=bob,response=0123abcd4567 end", new[] { "0123abcd4567", "bob" }),
            ("config token=\"a \\\" b secretTail\" next", new[] { "secretTail", " b " }),
            ("config password='it\\'s secretTail2' next", new[] { "secretTail2" }),
            ("Cookie: theme=dark; sid=cookieSid123; lang=en", new[] { "cookieSid123" }),
            ("Set-Cookie: PHPSESSID=abcdef0123456; path=/; HttpOnly", new[] { "abcdef0123456" }),
            ("Cookie: JSESSIONID=js77aa88; x=1", new[] { "js77aa88" }),
            ("registered path=CAPS/capSecret1/GetTexture for agent", new[] { "capSecret1" }),
            ("GET /cap/capSecret2/ HTTP/1.1", new[] { "capSecret2" }),
            ("POST /offline_hook/hookSecret3/SaveMessage/ 200", new[] { "hookSecret3" }),
            ("seed %2Fcap%2FcapSecret4%2Fseed", new[] { "capSecret4" }),
            // The account service's token (brief 123 item C1 stage 1): a bearer on the channel, an environment variable, a settings key and a blob of its own shape.
            ("account service call refused: Authorization: Bearer accountServiceTok0123456789abcdef from 10.0.0.9", new[] { "accountServiceTok0123456789abcdef" }),
            ("HALCYON__ACCOUNTSERVICE__TOKEN=acctSvcEnvTok0123456789 and account_service_token = \"acctSvcCfgTok987654\"", new[] { "acctSvcEnvTok0123456789", "acctSvcCfgTok987654" }),
            ("[AccountService] token_previous: oldAcctSvcTok55555", new[] { "oldAcctSvcTok55555" }),
            // The sign-up call (brief 123 item C1 stage 2): the body of POST /account-service/v1/signup/create, as a careless line or an exception message would carry it, and a form's fields.
            ("POST /account-service/v1/signup/create body {\"address\":\"203.0.113.7\",\"first\":\"Alice\",\"last\":\"Jones\",\"password\":\"signUpTypedPw99\"} 200", new[] { "signUpTypedPw99" }),
            ("sign-up form first=Alice&last=Jones&password=formTypedPw1234&password2=formTypedPw1234 refused", new[] { "formTypedPw1234" }),
            // The invitation codes (brief 123 item C1 stage 3): a code is 20 characters in four groups of five, typed in any case, with or without the dashes; it is in the sign-up body and the form, and in the answer of making one.
            ("POST /account-service/v1/signup/create body {\"address\":\"203.0.113.7\",\"first\":\"Alice\",\"last\":\"Jones\",\"password\":\"signUpTypedPw99\",\"code\":\"ABCDE-FGHJK-MNPQR-STVWX\"} 200", new[] { "ABCDE-FGHJK-MNPQR-STVWX", "signUpTypedPw99" }),
            ("sign-up form first=Alice&last=Jones&code=abcdefghjkmnpqrstvwx&password=formTypedPw1234 refused", new[] { "abcdefghjkmnpqrstvwx", "formTypedPw1234" }),
            ("sign-up form code=abcde fghjk mnpqr stvwx refused", new[] { "abcde fghjk mnpqr stvwx" }),
            ("invite code: 7M3K9-Q2W4E-R5T6Y-8P1ZX was refused", new[] { "7M3K9-Q2W4E-R5T6Y-8P1ZX" }),
            ("the typed invite_code=7m3k9q2w4er5t6y8p1zx did not match", new[] { "7m3k9q2w4er5t6y8p1zx" }),
            ("made {\"id\":\"0a0a0a0a-1111-2222-3333-444444444444\",\"code\":\"7M3K9-Q2W4E-R5T6Y-8P1ZX\",\"maxUses\":1}", new[] { "7M3K9-Q2W4E-R5T6Y-8P1ZX" }),
            ("exception while using ZZZZZ-11111-aaaaa-99999 for the account", new[] { "ZZZZZ-11111-aaaaa-99999" }),
            // The approval queue (brief 123 item C1 stage 4): an application code has the shape of an invitation code; it is in the status call's body, the apply answer and the form of the status page.
            ("POST /account-service/v1/signup/status body {\"address\":\"203.0.113.7\",\"code\":\"7M3K9-Q2W4E-R5T6Y-8P1ZX\"} 200", new[] { "7M3K9-Q2W4E-R5T6Y-8P1ZX" }),
            ("applied {\"outcome\":\"applied\",\"code\":\"7M3K9-Q2W4E-R5T6Y-8P1ZX\",\"days\":14}", new[] { "7M3K9-Q2W4E-R5T6Y-8P1ZX" }),
            ("application code: 7M3K9-Q2W4E-R5T6Y-8P1ZX was not found", new[] { "7M3K9-Q2W4E-R5T6Y-8P1ZX" }),
            ("the typed application_code=7m3k9q2w4er5t6y8p1zx did not match", new[] { "7m3k9q2w4er5t6y8p1zx" }),
            ("application code=typed-marker-xyz was not found", new[] { "typed-marker-xyz" }),
            // The password reset code (brief 123 item C3 stage 1): the operator's code has the shape of an invitation code; it is in the redeem call's body beside the new password, in the answer of making one, and a typed one may be in a line of its own.
            ("POST /account-service/v1/password-reset/redeem body {\"address\":\"203.0.113.7\",\"first\":\"Alice\",\"last\":\"Jones\",\"code\":\"7M3K9-Q2W4E-R5T6Y-8P1ZX\",\"new_password\":\"resetTypedPw99\"} 200", new[] { "7M3K9-Q2W4E-R5T6Y-8P1ZX", "resetTypedPw99" }),
            ("made {\"code\":\"7M3K9-Q2W4E-R5T6Y-8P1ZX\",\"expires\":\"2026-12-12T10:00:00+00:00\"}", new[] { "7M3K9-Q2W4E-R5T6Y-8P1ZX" }),
            ("reset code: 7M3K9-Q2W4E-R5T6Y-8P1ZX was refused", new[] { "7M3K9-Q2W4E-R5T6Y-8P1ZX" }),
            ("the typed reset_code=7m3k9q2w4er5t6y8p1zx did not match", new[] { "7m3k9q2w4er5t6y8p1zx" }),
            ("password reset code=typed-marker-xyz was not found", new[] { "typed-marker-xyz" }),
            ("standard base64 secret c3VwZXJzZWNyZXQr/dmFsdWUvd2l0aC9zbGFzaGVz+K2FuZCtwbHVzZXMrYWJjZGVmZ2g= end", new[] { "c3VwZXJzZWNyZXQr/dmFsdWUvd2l0aC9zbGFzaGVz+K2FuZCtwbHVzZXMrYWJjZGVmZ2g=" }),
            // The sign-in token and the browser session (brief 123 item C4 stage 1): a login answer's two fields, the call that exchanges a token, the cookie a browser holds, the value on its own, and the hash the store keeps of either.
            ("login answer openid_url=https://grid.example.org/session openid_token=token=Wq3Zr7LkP0xYv2NbT5cHs8Jd1FgA4mEu6RoXiB9nKyQ", new[] { "Wq3Zr7LkP0xYv2NbT5cHs8Jd1FgA4mEu6RoXiB9nKyQ" }),
            ("POST /account-service/v1/session/exchange body {\"token\":\"Wq3Zr7LkP0xYv2NbT5cHs8Jd1FgA4mEu6RoXiB9nKyQ\"} 200", new[] { "Wq3Zr7LkP0xYv2NbT5cHs8Jd1FgA4mEu6RoXiB9nKyQ" }),
            ("POST /account-service/v1/session/check body {\"session\":\"Hk8Vt1QzS4wJm7Pc0XeB3nLyD6RaUf2GoI5TsN9Zv-A\"} 200", new[] { "Hk8Vt1QzS4wJm7Pc0XeB3nLyD6RaUf2GoI5TsN9Zv-A" }),
            ("Cookie: theme=dark; halcyon_session=Hk8Vt1QzS4wJm7Pc0XeB3nLyD6RaUf2GoI5TsN9Zv-A; lang=en", new[] { "Hk8Vt1QzS4wJm7Pc0XeB3nLyD6RaUf2GoI5TsN9Zv-A" }),
            ("Set-Cookie: halcyon_session=Hk8Vt1QzS4wJm7Pc0XeB3nLyD6RaUf2GoI5TsN9Zv-A; Path=/; Secure; HttpOnly", new[] { "Hk8Vt1QzS4wJm7Pc0XeB3nLyD6RaUf2GoI5TsN9Zv-A" }),
            ("exchange of Wq3Zr7LkP0xYv2NbT5cHs8Jd1FgA4mEu6RoXiB9nKyQ was refused", new[] { "Wq3Zr7LkP0xYv2NbT5cHs8Jd1FgA4mEu6RoXiB9nKyQ" }),
            ("sign-in token stored as 3f2a9c4e8b1d7a6f5e0c2b9d4a8e1f7c6b3d5a9e2c8f4b1a7d6e0c3f9a5b2d84 for 120 s", new[] { "3f2a9c4e8b1d7a6f5e0c2b9d4a8e1f7c6b3d5a9e2c8f4b1a7d6e0c3f9a5b2d84" }),
            ("anti_forgery=Zp6Lq9Xw2Cv5Bn8Ma1Ks4Jd7Hg0Fe3Rt6Yu9Io2PlK", new[] { "Zp6Lq9Xw2Cv5Bn8Ma1Ks4Jd7Hg0Fe3Rt6Yu9Io2PlK" }),
            // Two-factor login (brief 123 item C5 stage 1): a typed code, a recovery code (16 characters of base 32 in four groups of four, typed in any case, with or without the dashes), the key an authenticator app is given, the grid's own key and the device value.
            ("POST /account-service/v1/account/two-factor body {\"action\":\"confirm\",\"session\":\"Hk8Vt1QzS4wJm7Pc0XeB3nLyD6RaUf2GoI5TsN9Zv-A\",\"code\":\"492039\"} 200", new[] { "492039", "Hk8Vt1QzS4wJm7Pc0XeB3nLyD6RaUf2GoI5TsN9Zv-A" }),
            ("the typed code=492 039 was wrong", new[] { "492 039" }),
            ("two-factor code: 492-039 refused for the account", new[] { "492-039" }),
            ("recovery code: ABCD-EFGH-IJKL-MNOP was used", new[] { "ABCD-EFGH-IJKL-MNOP" }),
            ("the typed recovery_code=abcdefghijklmnop did not match", new[] { "abcdefghijklmnop" }),
            ("recovery code=typed-marker-xyz was not found", new[] { "typed-marker-xyz" }),
            ("made {\"outcome\":\"ok\",\"recovery_codes\":[\"ABCD-EFGH-IJKL-MNOP\",\"QRST-UVWX-YZ23-4567\"]}", new[] { "ABCD-EFGH-IJKL-MNOP", "QRST-UVWX-YZ23-4567" }),
            ("exception while using ZZZZ-2222-aaaa-7777 for the account", new[] { "ZZZZ-2222-aaaa-7777" }),
            ("begun {\"outcome\":\"ok\",\"secret\":\"JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP\",\"digits\":6}", new[] { "JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP" }),
            ("otpauth://totp/Halcyon:Alice%20Jones?secret=JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP&issuer=Halcyon", new[] { "JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP" }),
            ("HALCYON__TWOFACTOR__SECRET_KEY=000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f", new[] { "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f" }),
            ("two-factor key file holds 000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f", new[] { "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f" }),
            ("login answer mfa_hash=5f0c2e7a91b34d68a0f1c3e5b7d9a2c4e6f8b0d1a3c5e7f9b1d3a5c7e9f0b2d4 for the next login", new[] { "5f0c2e7a91b34d68a0f1c3e5b7d9a2c4e6f8b0d1a3c5e7f9b1d3a5c7e9f0b2d4" }),
            ("login form token=492039&mfa_hash=0f1e2d3c4b5a69788796a5b4c3d2e1f00f1e2d3c4b5a69788796a5b4c3d2e1f0", new[] { "492039", "0f1e2d3c4b5a69788796a5b4c3d2e1f00f1e2d3c4b5a69788796a5b4c3d2e1f0" }),
            // Stage 2: the admin login's body, and the viewer's request fields, in a line a careless log statement might write.
            ("POST /v1/auth/login body {\"name\":\"Grid Owner\",\"code\":\"492039\"} 401", new[] { "492039" }),
            ("POST /v1/auth/login body {\"name\":\"Grid Owner\",\"code\":\"ABCD-EFGH-IJKL-MNOP\"} 200", new[] { "ABCD-EFGH-IJKL-MNOP" }),
            ("login_to_simulator fields {\"token\":\"492 039\",\"mfa_hash\":\"9c1e5b7a3d2f48a6b0c4e8d2f6a0b4c8e2d6f0a4b8c2e6d0f4a8b2c6e0d4f8a2\",\"mac\":\"aa:bb:cc:dd:ee:01\"}", new[] { "492 039", "9c1e5b7a3d2f48a6b0c4e8d2f6a0b4c8e2d6f0a4b8c2e6d0f4a8b2c6e0d4f8a2" }),
        };

        /// <summary>
        /// A session id and a secure session id are bare UUIDs, which have no shape of their own; only the key in front of one gives it away. The code does not log them (the source guard
        /// test), and these keys are the net under that.
        /// </summary>
        [TestCase("could not add client: cc=987654 ses=0a1b2c3d-1111-2222-3333-444455556666", "0a1b2c3d-1111-2222-3333-444455556666")]
        [TestCase("login ok sid=0a1b2c3d-1111-2222-3333-444455556666 for x", "0a1b2c3d-1111-2222-3333-444455556666")]
        [TestCase("Verifying session: 0a1b2c3d-1111-2222-3333-444455556666", "0a1b2c3d-1111-2222-3333-444455556666")]
        [TestCase("sessionID=0a1b2c3d-1111-2222-3333-444455556666 mismatch", "0a1b2c3d-1111-2222-3333-444455556666")]
        [TestCase("{\"SecureSessionId\":\"0a1b2c3d-1111-2222-3333-444455556666\"}", "0a1b2c3d-1111-2222-3333-444455556666")]
        [TestCase("m_session=0a1b2c3d-1111-2222-3333-444455556666", "0a1b2c3d-1111-2222-3333-444455556666")]
        [TestCase("circuit=4242424 opened", "4242424")]
        [TestCase("circuitCode: 4242424 opened", "4242424")]
        public void ASessionOrCircuitKeyHidesItsValue(string line, string secret)
        {
            string cleaned = LogRedaction.Redact(line);

            Assert.That(cleaned, Does.Not.Contain(secret));
            Assert.That(cleaned, Does.Contain("[redacted"));
        }

        [TestCase("processes: 3, uses=4, cases=9 and a posse=2")]
        [TestCase("Region Plaza has 12 objects and 3 users; sidebar=open")]
        public void TheShortSessionKeysOnlyMatchAsWholeNames(string line)
        {
            Assert.That(LogRedaction.Redact(line), Is.EqualTo(line));
        }

        [Test]
        public void EveryHostileLineLosesItsSecrets()
        {
            foreach ((string line, string[] secrets) in Hostile)
            {
                string cleaned = LogRedaction.Redact(line);
                foreach (string secret in secrets)
                    Assert.That(cleaned, Does.Not.Contain(secret), "from: " + line);
                Assert.That(cleaned, Does.Contain("[redacted"), "something was marked in: " + line);
            }
        }

        [Test]
        public void TheRuleIsAppliedTwiceWithTheSameResult()
        {
            foreach ((string line, _) in Hostile)
                Assert.That(LogRedaction.Redact(LogRedaction.Redact(line)), Is.EqualTo(LogRedaction.Redact(line)), line);
        }

        [TestCase("[ADMIN-API] user 0a0a0a0a-1111-2222-3333-444444444444 token 0123456789abcdef0123456789abcdef kind service op process.restart target simulator-9000 outcome ok job -")]
        [TestCase("2026-11-18 12:00:00,123 [Main] INFO  Halcyon.Region.Scene [STARTUP]: Region Plaza (id 0a0a0a0a-1111-2222-3333-444444444444) is up at 128,128 on port 9000")]
        [TestCase("Loading /home/someone/develop/halcyon/artifacts/bin/Halcyon/debug/Halcyon.dll took 12 ms")]
        [TestCase("Basic information about the region: the keyboard layout is fine; monthly total=42")]
        [TestCase("[CAPS]: Recreating caps for agent 0a0a0a0a-1111-2222-3333-444444444444.  The new caps path is the old one.")]
        [TestCase("Region 'Hash Brown Plaza' has 12 objects, 40 prims; owner Test User")]
        [TestCase("the URL is http://sim.example.org:9000/simstatus/ and the caps are served from /CAPS/ only")]
        [TestCase("exit code=1 after 3 retries; status code: 404; zip code 90210; the code is clean")]
        [TestCase("two-factor login is on for 3 accounts; the recovery codes left are 9; code 7 of 10; the TOTP step is 59259262")]
        [TestCase("exit code=123 and status code: 4040 and phone code=12")]
        [TestCase("Account 0a0a0a0a-1111-2222-3333-444444444444 turned two-factor off: removed 1 key, 10 recovery codes and 2 computers")]
        [TestCase("admin-api sign-up invite.make id 0a0a0a0a-1111-2222-3333-444444444444 outcome ok")]
        [TestCase("Halcyon-Region-Plaza-Terrain-Backup finished: three-word-names are not codes")]
        [TestCase("")]
        public void OrdinaryLinesAreLeftAlone(string line)
        {
            Assert.That(LogRedaction.Redact(line), Is.EqualTo(line));
        }

        [Test]
        public void ANullLineIsNothing()
        {
            Assert.That(LogRedaction.Redact(null), Is.Null);
        }

        [TestCase("path of the CAPS folder is fine and so is caps lock")]
        [TestCase("the capacity/limit is 5 and /capital/x too")]
        [TestCase("bearer of bad news, bearers: none")]
        public void TheNewShapesLeaveOrdinaryTextAlone(string line)
        {
            Assert.That(LogRedaction.Redact(line), Is.EqualTo(line));
        }

        [Test]
        public void AHugeLineWithNothingToHideIsCheapAndOneThatWouldBeSlowIsRefusedNotPassed()
        {
            string[] shapes =
            {
                string.Concat(Enumerable.Repeat("Digest a=\"", 800)),
                "Digest " + string.Concat(Enumerable.Repeat("a=1 ", 2000)),
                "Digest " + string.Concat(Enumerable.Repeat("a=\"\\\\", 2000)),
                string.Concat(Enumerable.Repeat("bearer:", 1100)),
                "bearer" + new string(' ', 8000) + ":",
                "token=\"" + string.Concat(Enumerable.Repeat("\\\"", 3000)),
                string.Concat(Enumerable.Repeat("password='\\'", 700)),
                string.Concat(Enumerable.Repeat("sid=", 2000)),
                string.Concat(Enumerable.Repeat("caps/", 1600)),
                string.Concat(Enumerable.Repeat("%2Fcap%2F", 900)),
                string.Concat(Enumerable.Repeat("offline_hook/", 600)),
                new string(' ', 8192) + "Digest",
                "Digest " + new string(' ', 8000) + "a=1",
                new string('a', 8192),
                new string('=', 8192),
                string.Concat(Enumerable.Repeat("token=", 1500)),
                string.Concat(Enumerable.Repeat("a=b;", 2000)),
                string.Concat(Enumerable.Repeat("/CAPS/", 1500)),
                new string('/', 8192) + "@" + new string('x', 100),
                string.Concat(Enumerable.Repeat("Server=", 1000)),
                string.Concat(Enumerable.Repeat("x@", 3000)),
            };

            LogRedaction.Redact("warm up the compiled expressions: Server=a;Uid=b; token=c Digest a=1 bearer: x /CAPS/y");
            foreach (string shape in shapes)
            {
                Stopwatch timer = Stopwatch.StartNew();
                string cleaned = LogRedaction.Redact(shape);
                // A few milliseconds is the real cost; the margin is for a loaded machine. The 250 ms limit fails a line closed, and none of these may reach it.
                Assert.That(timer.ElapsedMilliseconds, Is.LessThan(200), "a line of " + shape.Length + " characters starting " + shape.Substring(0, 12));
                Assert.That(cleaned, Is.Not.EqualTo(LogRedaction.Unchecked), "checked in time, not refused: " + shape.Substring(0, 12));
            }
        }
    }
}
