using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Console;
using Halcyon.Region.CoreModules.Scripting.HttpRequest;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// What the script HTTP module says about a request a throttle refused: one line naming the limit that was reached when <c>HTTP_VERBOSE_THROTTLE</c> is on (it is by default), nothing when it is off or
    /// when the request was not refused by a throttle. What the script receives (the null key, or with <c>HTTP_EXTENDED_ERROR</c> a key and an <c>http_response</c> of status 420) is the same either way.
    /// The module runs as a region loads it, against a local listener that takes connections and never answers, so requests stay waiting.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ScriptHttpThrottleNoticeTests
    {
        private const string OptionVerboseThrottle = "4";
        private const string OptionExtendedError = "9";

        private Scene m_scene;
        private ICommandConsole m_previousConsole;
        private HttpRequestModule m_module;
        private TcpListener m_listener;
        private string m_url;
        private readonly Dictionary<string, string> m_headers = new Dictionary<string, string>();

        [SetUp]
        public void LoadTheModuleAsARegionDoes()
        {
            m_scene = SceneHelper.CreateScene(0, 1000, 1000);
            m_previousConsole = MainConsole.Instance;
            MainConsole.Instance = new CommandConsole("Test");

            ConfigSource config = new ConfigSource();
            config.AddConfig("Startup");
            m_module = new HttpRequestModule();
            m_module.Initialize(m_scene, config);

            m_listener = new TcpListener(IPAddress.Loopback, 0);
            m_listener.Start(1000);
            m_url = "http://127.0.0.1:" + ((IPEndPoint)m_listener.LocalEndpoint).Port + "/";
        }

        [TearDown]
        public void StopListening()
        {
            m_listener.Stop();
            MainConsole.Instance = m_previousConsole;
            SceneHelper.TearDownScene(m_scene);
        }

        private UUID Start(UUID sog, string[] parms, out string notice, string url = null)
        {
            return ((IHttpRequestModule)m_module).StartHttpRequest(sog, 1, UUID.Random(), url ?? m_url, parms, m_headers, "", m_scene.RegionInfo.RegionID, out notice);
        }

        private static readonly string[] NoOptions = new string[0];

        [Test]
        public void ARequestThatWasNotSlowLeavesTheSlowQueuesCountAsItWas()
        {
            // A port nobody listens on: each request fails at once and completes, as a quick request does.
            TcpListener closed = new TcpListener(IPAddress.Loopback, 0);
            closed.Start();
            string refused = "http://127.0.0.1:" + ((IPEndPoint)closed.LocalEndpoint).Port + "/";
            closed.Stop();

            BindingFlags all = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo slowCount = typeof(HttpRequestModule).GetField("m_numLowPriorityQueued", all);
            FieldInfo pending = typeof(HttpRequestModule).GetField("m_pendingRequests", all);
            Assert.That(slowCount, Is.Not.Null);
            Assert.That(pending, Is.Not.Null);

            string notice;
            for (int i = 0; i < 5; i++)
                Assert.That(Start(UUID.Random(), NoOptions, out notice, refused), Is.Not.EqualTo(UUID.Zero));

            DateTime until = DateTime.UtcNow.AddSeconds(20);
            while (((System.Collections.ICollection)pending.GetValue(m_module)).Count > 0 && DateTime.UtcNow < until)
                System.Threading.Thread.Sleep(20);

            Assert.That(((System.Collections.ICollection)pending.GetValue(m_module)).Count, Is.Zero, "every request completed");
            Assert.That(slowCount.GetValue(m_module), Is.EqualTo(0), "only a request that was queued as slow gives its place back: five quick ones leave the count at 0, never below");
        }

        [Test]
        public void ARequestTheObjectsQueueRefusesSaysSoOnceByDefaultAndTheScriptGetsTheNullKey()
        {
            UUID sog = UUID.Random();
            string notice;
            for (int i = 0; i < 10; i++)
                Start(sog, NoOptions, out notice);

            UUID answer = Start(sog, NoOptions, out notice);

            Assert.That(answer, Is.EqualTo(UUID.Zero));
            Assert.That(notice, Is.Not.Null.And.Not.Empty);
            Assert.That(notice, Does.Not.Contain("\n"), "one line");
            Assert.That(notice, Does.Contain("object").IgnoreCase.And.Contain("10"), "it names the limit: the object's queue, and its size");
        }

        [Test]
        public void AVerboseThrottleOfTrueSaysTheSameAsTheDefault()
        {
            UUID sog = UUID.Random();
            string notice;
            for (int i = 0; i < 10; i++)
                Start(sog, NoOptions, out notice);

            Start(sog, new[] { OptionVerboseThrottle, "1" }, out notice);

            Assert.That(notice, Is.Not.Null.And.Not.Empty);
        }

        [Test]
        public void AVerboseThrottleOfFalseSaysNothingAndTheScriptStillGetsTheNullKey()
        {
            UUID sog = UUID.Random();
            string notice;
            for (int i = 0; i < 10; i++)
                Start(sog, NoOptions, out notice);

            UUID answer = Start(sog, new[] { OptionVerboseThrottle, "0" }, out notice);

            Assert.That(answer, Is.EqualTo(UUID.Zero));
            Assert.That(notice, Is.Null);
        }

        [Test]
        public void TheExtendedErrorAnswersStatus420WhetherOrNotTheThrottleSpeaks()
        {
            foreach (string verbose in new[] { "1", "0" })
            {
                UUID sog = UUID.Random();
                string notice;
                for (int i = 0; i < 10; i++)
                    Start(sog, NoOptions, out notice);

                UUID key = Start(sog, new[] { OptionExtendedError, "1", OptionVerboseThrottle, verbose }, out notice);

                Assert.That(key, Is.Not.EqualTo(UUID.Zero), "a key, as before (verbose " + verbose + ")");
                Assert.That(notice == null, Is.EqualTo(verbose == "0"), "verbose " + verbose);
                HttpRequestObject answer = null;
                IServiceRequest next;
                while ((next = m_module.GetNextCompletedRequest()) != null)
                    if (next.ReqID == key)
                        answer = (HttpRequestObject)next;
                Assert.That(answer, Is.Not.Null, "an http_response is queued under the key");
                Assert.That(answer.Status, Is.EqualTo(420));
            }
        }

        [Test]
        public void ARequestTheRegionsQueueRefusesSaysSo()
        {
            string notice;
            for (int i = 0; i < 200; i++)
            {
                Assert.That(Start(UUID.Random(), NoOptions, out notice), Is.Not.EqualTo(UUID.Zero), "the setup: request " + i + " is taken");
                Assert.That(notice, Is.Null);
            }

            UUID answer = Start(UUID.Random(), NoOptions, out notice);
            Assert.That(answer, Is.EqualTo(UUID.Zero));
            Assert.That(notice, Is.Not.Null.And.Not.Empty);
            Assert.That(notice, Does.Not.Contain("\n"), "one line");
            Assert.That(notice, Does.Contain("region").IgnoreCase.And.Contain("200"), "it names the limit: the region's queue, and its size");
            Assert.That(notice, Does.Not.Contain("slow").IgnoreCase);

            Assert.That(Start(UUID.Random(), new[] { OptionVerboseThrottle, "0" }, out notice), Is.EqualTo(UUID.Zero));
            Assert.That(notice, Is.Null, "FALSE says nothing");
        }

        [Test]
        public void ARequestTheSlowQueueRefusesSaysSo()
        {
            UUID slow = UUID.Random();
            MakeTheObjectSlowAndTheSlowQueueFull(slow);

            string notice;
            UUID answer = Start(slow, NoOptions, out notice);

            Assert.That(answer, Is.EqualTo(UUID.Zero));
            Assert.That(notice, Is.Not.Null.And.Not.Empty);
            Assert.That(notice, Does.Not.Contain("\n"), "one line");
            Assert.That(notice, Does.Contain("slow").IgnoreCase.And.Contain("50"), "it names the limit: the slow queue, and its size");

            Assert.That(Start(slow, new[] { OptionVerboseThrottle, "0" }, out notice), Is.EqualTo(UUID.Zero));
            Assert.That(notice, Is.Null, "FALSE says nothing");
        }

        [Test]
        public void TheThreeLimitsAreNamedApart()
        {
            UUID busy = UUID.Random();
            string notice;
            for (int i = 0; i < 10; i++)
                Start(busy, NoOptions, out notice);
            Start(busy, NoOptions, out string objectNotice);

            UUID slow = UUID.Random();
            MakeTheObjectSlowAndTheSlowQueueFull(slow);
            Start(slow, NoOptions, out string slowNotice);

            for (int i = 0; i < 190; i++)
                Start(UUID.Random(), NoOptions, out notice);
            Start(UUID.Random(), NoOptions, out string regionNotice);

            Assert.That(new[] { objectNotice, slowNotice, regionNotice }, Is.All.Not.Null);
            Assert.That(new[] { objectNotice, slowNotice, regionNotice }, Is.Unique);
        }

        [Test]
        public void ARequestNoThrottleRefusedSaysNothing()
        {
            string notice;
            UUID answer = Start(UUID.Random(), NoOptions, out notice);

            Assert.That(answer, Is.Not.EqualTo(UUID.Zero));
            Assert.That(notice, Is.Null);
        }

        [Test]
        public void ARequestRefusedForAnotherReasonSaysNothing()
        {
            string notice;

            Assert.That(Start(UUID.Random(), NoOptions, out notice, url: ""), Is.EqualTo(UUID.Zero), "an empty address");
            Assert.That(notice, Is.Null);

            Assert.That(Start(UUID.Random(), new[] { OptionVerboseThrottle, "banana" }, out notice), Is.EqualTo(UUID.Zero), "an option that is not a number");
            Assert.That(notice, Is.Null);
        }

        /// <summary>An object the module has found slow (its requests go to the slow queue), with the slow queue full.</summary>
        private void MakeTheObjectSlowAndTheSlowQueueFull(UUID sog)
        {
            BindingFlags all = BindingFlags.Instance | BindingFlags.NonPublic;
            Type module = typeof(HttpRequestModule);
            Type priority = module.GetNestedType("ObjectPriority", BindingFlags.NonPublic);
            module.GetMethod("SetObjectPriority", all).Invoke(m_module, new object[] { sog, Enum.ToObject(priority, 0) });
            module.GetField("m_numLowPriorityQueued", all).SetValue(m_module, 50);
        }
    }
}
