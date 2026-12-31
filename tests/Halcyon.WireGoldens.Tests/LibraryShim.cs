using System.Collections;
using System.Collections.Generic;
using Halcyon.Framework;
using XmlRpcCore;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>
    /// The few places the tests touch the XmlRpcCore API itself, kept here so that the upgrade from 3.2 to 4.0 changes this file and no golden file.
    /// </summary>
    internal static class LibraryShim
    {
        public static XmlRpcRequest Request(string method, params object[] parameters)
        {
            return new XmlRpcRequest(method, new List<object>(parameters));
        }

        public static XmlRpcResponse Ok(object value)
        {
            XmlRpcResponse response = new XmlRpcResponse();
            response.Value = value;
            return response;
        }

        public static XmlRpcResponse Fault(int code, string message)
        {
            return XmlRpcFault.Create(code, message);
        }

        public static IList Params(XmlRpcRequest request)
        {
            return (IList)request.Params;
        }
    }
}
