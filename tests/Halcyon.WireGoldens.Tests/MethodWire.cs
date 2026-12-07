using System;
using System.Collections;
using System.Net;
using System.Text;
using Halcyon.Framework;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>
    /// One grid-internal XML-RPC exchange recorded under Golden/methods/: the request exactly as a client sends it (<c>XmlRpcWire.Send</c>, captured by a peer on a socket), what the
    /// server reads of it, the answer exactly as a server sends it (<c>XmlRpcWire.SerializeToUtf8</c>) and what a client reads of that. Structs built in a Hashtable have their members in
    /// name order in the recorded bytes (<see cref="Golden.SortMembers"/>), every other byte is as sent.
    /// </summary>
    internal static class MethodWire
    {
        /// <summary>A request as a client sends it, from the real <c>Send</c>.</summary>
        public static string Sent(string method, params object[] parameters)
        {
            using (PeerServer peer = new PeerServer(XmlRpcWire.SerializeToUtf8(LibraryShim.Ok(ValueCases.Struct("ok", "yes")))))
            {
                LibraryShim.Request(method, parameters).Send(peer.BaseUrl + "/rpc", 10000);
                Assert.That(peer.Calls, Has.Count.EqualTo(1));
                return Golden.SortMembers(new UTF8Encoding(false).GetString(peer.Calls[0].Body));
            }
        }

        /// <summary>The answer as a server sends it.</summary>
        public static string Answer(XmlRpcResponse response)
        {
            return Golden.SortMembers(new UTF8Encoding(false).GetString(XmlRpcWire.SerializeToUtf8(response)));
        }

        /// <summary>Records (or checks) the four files of a method's exchange.</summary>
        public static void Exchange(string name, string requestXml, string answerXml)
        {
            Golden.CheckText("methods/" + name + ".request.xml", requestXml);
            Golden.CheckText("methods/" + name + ".request.read.txt", ParseGoldenTests.Request(requestXml));
            Golden.CheckText("methods/" + name + ".answer.xml", answerXml);
            Golden.CheckText("methods/" + name + ".answer.read.txt", ParseGoldenTests.Response(answerXml));
        }

        /// <summary>
        /// A served method: the client's request goes over the wire, the server reads it with <c>DeserializeRequest</c> from the bytes (so what the handler sees is what the wire gave it),
        /// calls the handler, and the answer is what the server would send.
        /// </summary>
        public static void Serve(string name, string method, Hashtable data, Func<XmlRpcRequest, IPEndPoint, XmlRpcResponse> handler)
        {
            string sent = Sent(method, data);
            XmlRpcRequest read = XmlRpcWire.DeserializeRequest(sent);
            XmlRpcResponse response = handler(read, new IPEndPoint(IPAddress.Loopback, 5555));
            Exchange(name, sent, Answer(response));
        }
    }
}
