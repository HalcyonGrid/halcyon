using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Metrics;
using Halcyon.Simulator.Tests.Metrics;
using NUnit.Framework;

/// <summary>As every process of a grid does at its start (<see cref="HttpClientMetrics"/>): before any test of this assembly sends a request. In no namespace, so that it is for the whole assembly.</summary>
[SetUpFixture]
public class HttpClientMetricsAreOffAsInAProcess
{
    public static bool Known;

    [OneTimeSetUp]
    public void TurnOff()
    {
        Known = HttpClientMetrics.TurnOff();
    }
}

namespace Halcyon.Framework.Tests.Metrics
{
    /// <summary>What the runtime keeps of a request a process sent: nothing (<see cref="HttpClientMetrics"/>).</summary>
    [TestFixture]
    public class HttpClientMetricsTests
    {
        [Test]
        public void ARequestLeavesNoInstrumentBehindAndHalcyonsOwnMetersStillRecord()
        {
            Assert.That(HttpClientMetricsAreOffAsInAProcess.Known, Is.True, "the part of the runtime that reads the switch has another name: see HttpClientMetrics");

            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            string url = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/";
            const int Requests = 6;
            Task server = Task.Run(() => Answer(listener, Requests));
            try
            {
                for (int i = 0; i < Requests / 2; i++)
                {
#pragma warning disable SYSLIB0014 // the script requests' own way
                    HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
#pragma warning restore SYSLIB0014
                    OutsideCertificateCheck.Apply(request);
                    using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                        Assert.That((int)response.StatusCode, Is.EqualTo(200));

                    using (HttpClient client = new HttpClient(new SocketsHttpHandler { UseProxy = false }))
                    using (HttpResponseMessage response = client.Send(new HttpRequestMessage(HttpMethod.Get, url)))
                        Assert.That((int)response.StatusCode, Is.EqualTo(200));
                }
                Assert.That(server.Wait(10000), Is.True);
            }
            finally
            {
                listener.Stop();
            }

            // A listener is told of every instrument there is when it starts.
            List<string> kept = new List<string>();
            long counted = 0;
            using (Meter own = new Meter("Halcyon.Framework.Tests.HttpClientMetrics"))
            using (MeterListener meters = new MeterListener())
            {
                Counter<long> counter = own.CreateCounter<long>("counted");
                meters.InstrumentPublished = (instrument, l) =>
                {
                    if (instrument.Meter.Name == "System.Net.Http")
                        lock (kept) kept.Add(instrument.Name);
                    if (ReferenceEquals(instrument, counter))
                        l.EnableMeasurementEvents(instrument);
                };
                meters.SetMeasurementEventCallback<long>((instrument, value, tags, state) => counted += value);
                meters.Start();
                counter.Add(3);
            }

            Assert.That(kept, Is.Empty, "the runtime keeps these for good");
            Assert.That(counted, Is.EqualTo(3), "a meter of Halcyon's own records");
        }

        private static void Answer(TcpListener listener, int times)
        {
            byte[] answer = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok");
            for (int i = 0; i < times; i++)
            {
                using (TcpClient client = listener.AcceptTcpClient())
                using (StreamReader reader = new StreamReader(client.GetStream()))
                {
                    while (!string.IsNullOrEmpty(reader.ReadLine()))
                    {
                    }
                    client.GetStream().Write(answer);
                }
            }
        }

        [Test]
        public void EveryServerProcessTurnsThemOffAtItsStart()
        {
            string root = Path.Combine(MetricsCatalog.RepositoryRoot(), "src");
            Regex main = new Regex(@"static (async )?(int|void|Task|Task<int>) (Main|Run<TSettings>)\(string\[\] args", RegexOptions.CultureInvariant);
            List<string> without = new List<string>();
            int mains = 0;
            foreach (string file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)))
            {
                string name = Path.GetFileName(file);
                if (name != "Program.cs" && name != "Main.cs" && name != "Application.cs" && name != "ServiceProgram.cs")
                    continue;
                string text = File.ReadAllText(file);
                if (!main.IsMatch(text))
                    continue;
                mains++;
                if (!text.Contains("HttpClientMetrics.TurnOff();") && !text.Contains("return ServiceProgram.Run("))
                    without.Add(Path.GetRelativePath(root, file));
            }

            Assert.That(mains, Is.GreaterThanOrEqualTo(10), "nine processes and the start the services share");
            Assert.That(without, Is.Empty, "a process that sends requests keeps memory for each");
        }
    }
}
