using XmlRpcCore;

namespace OpenSim.Framework
{
    public static class XmlRpcRequestExtensions
    {
        /// <summary>
        /// Appends a parameter to the request. <c>XmlRpcRequest.ParamsGeneric</c> returns a copy on every
        /// call, so adding to it directly is lost; the list has to be assigned back.
        /// </summary>
        public static void AddParam(this XmlRpcRequest request, object value)
        {
            var parameters = request.ParamsGeneric;
            parameters.Add(value);
            request.ParamsGeneric = parameters;
        }
    }
}
