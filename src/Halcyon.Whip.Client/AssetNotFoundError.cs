using System;

namespace Halcyon.Whip.Client
{
    /// <summary>
    /// The server answered that it does not have the asset. Every other <see cref="AssetServerError"/>
    /// (a lost connection, a server-side error) says nothing about whether the asset exists.
    /// </summary>
    public class AssetNotFoundError : AssetServerError
    {
        public AssetNotFoundError(string message) : base(message)
        {

        }
    }
}
