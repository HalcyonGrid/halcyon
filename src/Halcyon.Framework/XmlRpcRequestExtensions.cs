using System.Collections.Generic;
using XmlRpcCore;

namespace Halcyon.Framework
{
    public static class XmlRpcRequestExtensions
    {
        /// <summary>Appends a parameter to the request.</summary>
        public static void AddParam(this XmlRpcRequest request, object value)
        {
            request.Params.Add(value);
        }
    }

    /// <summary>
    /// What XmlRpcCore 3 did for a fault, which XmlRpcCore 4 leaves to the caller: a fault is a response whose value is the struct of <c>faultCode</c> and <c>faultString</c>
    /// (in that order, the order XmlRpcCs and XmlRpcCore 3 wrote them), flagged as a fault.
    /// </summary>
    public static class XmlRpcFault
    {
        /// <summary>Makes <paramref name="response"/> a fault with this code and text.</summary>
        public static void SetFault(this XmlRpcResponse response, int code, string message)
        {
            response.Value = new Dictionary<string, object>
            {
                { XmlRpcXmlTokens.FAULT_CODE, code },
                { XmlRpcXmlTokens.FAULT_STRING, message },
            };
            response.IsFault = true;
            response.FaultCode = code;
            response.FaultString = message;
        }

        /// <summary>A new fault response.</summary>
        public static XmlRpcResponse Create(int code, string message)
        {
            XmlRpcResponse response = new XmlRpcResponse();
            response.SetFault(code, message);
            return response;
        }
    }
}
