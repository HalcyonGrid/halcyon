using System;
using OpenSim.Data.MySQL;

namespace OpenSim.Grid.UserServer.Modules
{
    /// <summary>The grid's login level and message of the day (handoff brief 35 stage 4), read from MySQL through a short cache and written to it.</summary>
    public sealed class LoginSettings
    {
        public const int MaxMessageLength = 2048;

        public static readonly TimeSpan DefaultCacheFor = TimeSpan.FromSeconds(5);

        public LoginSettings(MySQLGridSettings store, int configuredLevel, string configuredMessage, TimeSpan cacheFor, TimeProvider time = null)
        {
            throw new NotImplementedException();
        }

        public int Level
        {
            get { throw new NotImplementedException(); }
        }

        public string Message
        {
            get { throw new NotImplementedException(); }
        }

        public void Update(int? level, string message)
        {
            throw new NotImplementedException();
        }
    }
}
