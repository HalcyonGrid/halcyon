using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Avatar.InstantMessage;
using Halcyon.Region.Framework.Interfaces;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The grid send of an instant message looks the recipient up and takes a variable time; on the thread pool, unchained, one sender's messages finish in any order, and
    /// so reach the undelivered handlers (the offline store) in any order. Sends for one (sender, recipient) pair run one after the other.
    /// </summary>
    [TestFixture]
    public class MessageTransferOrderTests
    {
        private sealed class SlowTransfer : MessageTransferModule
        {
            public readonly List<string> Order = new List<string>();
            public int InFlight, MostInFlight;

            public void Send(GridInstantMessage im)
            {
                SendGridInstantMessageViaXMLRPC(im, _ => { });
            }

            protected override void SendGridInstantMessageViaXMLRPCAsync(GridInstantMessage im, MessageResultNotification result, ulong prevRegionHandle, int tries)
            {
                int now = Interlocked.Increment(ref InFlight);
                lock (Order)
                    MostInFlight = Math.Max(MostInFlight, now);
                Thread.Sleep(im.message == "0" ? 120 : Random.Shared.Next(0, 20));   // the first is the slow one
                lock (Order)
                    Order.Add(im.message);
                Interlocked.Decrement(ref InFlight);
            }
        }

        private static GridInstantMessage Im(Guid from, Guid to, string text)
        {
            return new GridInstantMessage { fromAgentID = from, toAgentID = to, message = text, dialog = 0 };
        }

        [Test]
        public async Task SendsOfOnePairRunOneAfterTheOtherInTheOrderGiven()
        {
            SlowTransfer transfer = new SlowTransfer();
            Guid from = Guid.NewGuid(), to = Guid.NewGuid();

            for (int i = 0; i < 10; i++)
                transfer.Send(Im(from, to, i.ToString()));
            await WaitFor(() => { lock (transfer.Order) return transfer.Order.Count == 10; });

            Assert.That(transfer.Order, Is.EqualTo(Enumerable.Range(0, 10).Select(i => i.ToString())));
            Assert.That(transfer.MostInFlight, Is.EqualTo(1));
        }

        [Test]
        public async Task SendsOfDifferentPairsAreNotHeldBackByOneAnother()
        {
            SlowTransfer transfer = new SlowTransfer();

            for (int i = 0; i < 6; i++)
                transfer.Send(Im(Guid.NewGuid(), Guid.NewGuid(), "0"));
            await WaitFor(() => { lock (transfer.Order) return transfer.Order.Count == 6; });

            Assert.That(transfer.MostInFlight, Is.GreaterThan(1));
        }

        private static async Task WaitFor(Func<bool> done)
        {
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            while (!done())
            {
                Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "gave up waiting");
                await Task.Delay(10);
            }
        }
    }
}
