using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using Halcyon.Security;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Data;
using OpenSim.Framework;
using OpenSim.Framework.Communications.Capabilities;
using OpenSim.Framework.Communications.Services;
using OpenSim.Framework.Metrics;
using OpenSim.Framework.Servers.HttpServer;
using OpenSim.Region.Framework.Scenes;
using XmlRpcCore;

namespace Halcyon.Simulator.Tests.Metrics
{
    /// <summary>
    /// Cardinality (ADR 0038 point 5; brief 45 stage B item 3): every attribute value any Halcyon instrument takes, with two regions running in
    /// one process, several users logging in, and requests made to capability paths that carry different IDs. A value that is an ID
    /// (other than the region's own) or a path would put a series per agent, capability or asset in the metrics backend: none may.
    /// Aperture's meter is not in this process; its own test (<c>ApertureMetricsTests</c>) makes the same check.
    /// </summary>
    [TestFixture]
    public class MetricsCardinalityTests
    {
        private sealed class Sample
        {
            public string Instrument;
            public string Key;
            public string Value;
        }

        private sealed class Login : LoginService
        {
            public bool Accept;
            public Login() : base(null, null, null, null, null) { }
            protected override RegionInfo RequestClosestRegion(string region) { return null; }
            protected override RegionInfo GetRegionInfo(ulong homeRegionHandle) { return null; }
            protected override RegionInfo GetRegionInfo(UUID homeRegionId) { return null; }
            protected override bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, LoginResponse response, string clientVersion) { return false; }
            public override UserProfileData GetTheUser(string firstname, string lastname) { return new UserProfileData { ID = UUID.Random(), FirstName = firstname, SurName = lastname }; }
            public override bool AuthenticateUser(UserProfileData profile, string password, out PasswordOutcome outcome)
            {
                outcome = Accept ? PasswordOutcome.Accepted : PasswordOutcome.Rejected;
                return Accept;
            }
        }

        private static ushort FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }

        private static string Text(object value)
        {
            return value == null ? "" : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
        }

        [Test]
        public void NoAttributeOfAnyHalcyonInstrumentIsAnIdOtherThanTheRegionsOrAPath()
        {
            ConcurrentBag<Sample> samples = new ConcurrentBag<Sample>();
            string[] meters = MetricsExport.HalcyonMeterNames.ToArray();

            using MeterListener listener = new MeterListener();
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (meters.Contains(instrument.Meter.Name))
                    l.EnableMeasurementEvents(instrument);
            };
            MeasurementCallback<long> onLong = (instrument, value, tags, state) => Take(samples, instrument, tags);
            MeasurementCallback<int> onInt = (instrument, value, tags, state) => Take(samples, instrument, tags);
            MeasurementCallback<double> onDouble = (instrument, value, tags, state) => Take(samples, instrument, tags);
            listener.SetMeasurementEventCallback(onLong);
            listener.SetMeasurementEventCallback(onInt);
            listener.SetMeasurementEventCallback(onDouble);
            listener.Start();

            UUID regionA = UUID.Random(), regionB = UUID.Random();
            Scene a = SceneHelper.CreateFullScene(FreePort(), 1000, 1000, regionA, "Region A");
            Scene b = SceneHelper.CreateFullScene(FreePort(), 1001, 1000, regionB, "Region B");
            try
            {
                a.Start();
                b.Start();

                // Requests to capability paths with different IDs, to a region's HTTP server, and to paths nothing serves.
                foreach (Scene scene in new[] { a, b })
                {
                    CapsHandlers caps = new CapsHandlers(scene.CommsManager.HttpServer);
                    for (int i = 0; i < 6; i++)
                    {
                        string path = "/CAPS/" + UUID.Random() + "/";
                        caps["GetThing" + (i % 2)] = new CapsHandler("GetThing", new RestStreamHandler("GET", path, (body, p, param, req, res) => "<ok/>"), false);
                        Get(scene, path + UUID.Random());
                        Get(scene, "/CAPS/" + UUID.Random() + "/missing");
                    }
                    Get(scene, "/agent/" + UUID.Random() + "/" + UUID.Random());
                }

                // A script answers an HTTP-in request with any status it likes (llHTTPResponse): every status from 200 to 999.
                a.CommsManager.HttpServer.AddStreamHandler(new RestStreamHandler("GET", "/scripted/", (body, p, param, req, res) =>
                {
                    res.StatusCode = int.Parse(param);
                    return "<ok/>";
                }, "ScriptedAnswer", "answers with the status it is asked for"));
                for (int status = 200; status <= 999; status++)
                {
                    try { Get(a, "/scripted/" + status); }
                    catch (HttpRequestException) { }
                }

                // Several users logging in: unknown or wrong, accepted past the password and refused, from different addresses.
                Login login = new Login();
                string[] versions = { "Firestorm 7.1", "Second Life 7.1.1", "Test Viewer " + Guid.NewGuid() };
                for (int i = 0; i < 12; i++)
                {
                    login.Accept = i % 3 == 0;
                    Hashtable data = new Hashtable { { "first", "User" + i }, { "last", "Resident" + UUID.Random().Guid.ToString("N") }, { "passwd", "$1$x" }, { "start", "last" }, { "version", versions[i % 3] } };
                    XmlRpcRequest request = new XmlRpcRequest("login_to_simulator", new ArrayList { data, "unused", new Uri("http://localhost:8002/") });
                    try
                    {
                        login.XmlRpcLoginMethod(request, new IPEndPoint(IPAddress.Parse("192.0.2." + (10 + i)), 40000 + i));
                    }
                    catch (NullReferenceException)
                    {
                        // Past the password the login needs a user manager this test has none of: the attempt is an error, which is counted.
                    }
                }

                // Asset reads and writes by many different IDs.
                OpenSim.Framework.AssetStore store = SceneHelper.CreateLocalAssetStore();
                for (int i = 0; i < 6; i++)
                    store.GetAsset(UUID.Random(), AssetRequestInfo.InternalRequest());

                // A script that compiles, one that does not.
                new Halcyon.Phlox.Glue.CompilerFrontend(new Halcyon.Phlox.Types.NullListener()).Compile("default { state_entry() { } }");
                InWorldz.Phlox.Engine.ScriptingMetrics.TimeCompile(() => new Halcyon.Phlox.Glue.CompilerFrontend(new Halcyon.Phlox.Types.NullListener()).Compile("not lsl {"));

                // Let the heartbeat run, then read the observable instruments as the exporter would.
                Thread.Sleep(400);
                listener.RecordObservableInstruments();
            }
            finally
            {
                a.Close();
                b.Close();
                SceneHelper.TearDownScene(a);
                SceneHelper.TearDownScene(b);
            }

            List<Sample> all = samples.ToList();
            Assert.That(all.Select(s => s.Instrument).Distinct().Count(), Is.GreaterThanOrEqualTo(8), "the test drove too few instruments to mean anything: " + string.Join(", ", all.Select(s => s.Instrument).Distinct()));

            // Only the region's own ID is an ID.
            foreach (Sample sample in all)
            {
                Assert.That(sample.Value, Does.Not.Contain("/"), sample.Instrument + " " + sample.Key + " holds a path");
                if (sample.Key == "halcyon.region.id")
                {
                    Assert.That(new[] { regionA.ToString(), regionB.ToString() }, Does.Contain(sample.Value), "a region ID that is not one of the two regions");
                    continue;
                }

                Assert.That(Guid.TryParse(sample.Value, out _), Is.False, sample.Instrument + " " + sample.Key + " holds an ID: " + sample.Value);
                Assert.That(sample.Value.Length, Is.LessThanOrEqualTo(64), sample.Instrument + " " + sample.Key + " holds long free text");
                Assert.That(Regex(sample.Value), Is.False, sample.Instrument + " " + sample.Key + " holds something that looks like an ID or an address: " + sample.Value);
            }

            // A short fixed list per key, not a value per request: the region's name takes the two regions' names, no more.
            foreach (IGrouping<string, Sample> key in all.GroupBy(s => s.Key))
                Assert.That(key.Select(s => s.Value).Distinct().Count(), Is.LessThanOrEqualTo(key.Key == "http.route" ? 30 : key.Key == "http.response.status_code" ? HttpMetrics.StandardStatusCodes.Count + 6 : 16), key.Key + " takes too many different values: " + string.Join(", ", key.Select(s => s.Value).Distinct().Take(20)));

            // The two regions are two series of the same instruments.
            Assert.That(all.Where(s => s.Key == "halcyon.region.id").Select(s => s.Value).Distinct(), Is.EquivalentTo(new[] { regionA.ToString(), regionB.ToString() }));
            // The routes are names: the capability's, never the path or a capability ID.
            Assert.That(all.Where(s => s.Key == "http.route").Select(s => s.Value), Does.Contain("GetThing0").And.Contain("_unmatched"));
        }

        /// <summary>Whether a value looks like a 32-digit hexadecimal ID, a dotted address or a long number.</summary>
        private static bool Regex(string value)
        {
            return System.Text.RegularExpressions.Regex.IsMatch(value, "[0-9a-fA-F]{16,}|\\d+\\.\\d+\\.\\d+\\.\\d+|^\\d{10,}$");
        }

        private static void Take(ConcurrentBag<Sample> samples, Instrument instrument, ReadOnlySpan<KeyValuePair<string, object>> tags)
        {
            foreach (KeyValuePair<string, object> tag in tags)
                samples.Add(new Sample { Instrument = instrument.Name, Key = tag.Key, Value = Text(tag.Value) });
        }

        private static void Get(Scene scene, string path)
        {
            using HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using HttpResponseMessage response = client.GetAsync("http://127.0.0.1:" + scene.CommsManager.HttpServer.Port + path).GetAwaiter().GetResult();
        }
    }
}
