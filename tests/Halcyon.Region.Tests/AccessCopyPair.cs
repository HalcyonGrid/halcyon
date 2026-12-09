using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using LibreMetaverse.StructuredData;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Two regions of one process, <see cref="West"/> at (1000, 1000) and <see cref="East"/> at (1001, 1000), each a full scene with its own HTTP server on a free port, as the grid places two regions
    /// (ADR 0050 point 4, handoff brief 63d-c stage C3). The copy moves over the route between the two servers. What a test drives: the clock both regions' access copies use (<see cref="Advance"/>: no sleeps), and
    /// the timer (<see cref="AccessCopyService.TimerEnabled"/> is off: a test calls <see cref="Pump"/> where the timer would). Each region is told the other is a registered neighbour that is up, as a grid does.
    /// </summary>
    public sealed class AccessCopyPair : IDisposable
    {
        public const string GridKey = "test";   // what a full test scene gives its region manager

        public readonly AccessCopyWorld West;
        public readonly AccessCopyWorld East;

        private long m_clock = 5_000_000;
        private readonly Dictionary<Scene, List<SimpleRegionInfo>> m_gridRecords = new Dictionary<Scene, List<SimpleRegionInfo>>();

        /// <param name="introduce">Whether each region is told, on the way in, that the other is up.</param>
        /// <param name="westStore">What the west region keeps what it stores in, when a test counts the calls to it.</param>
        /// <param name="eastStore">As <paramref name="westStore"/> for the east region.</param>
        public AccessCopyPair(bool introduce = true, IRegionDataStore westStore = null, IRegionDataStore eastStore = null)
        {
            West = new AccessCopyWorld(1000, 1000, westStore);
            East = new AccessCopyWorld(1001, 1000, eastStore);
            foreach (Scene scene in new[] { West.Scene, East.Scene })
            {
                scene.RegionInfo.ExternalHostName = "127.0.0.1";
                scene.RegionInfo.HttpPort = (uint)Port(scene);
                scene.GridSendKey = GridKey;
                scene.AccessCopyService.TimerEnabled = false;
                scene.AccessCopies.Clock = () => Interlocked.Read(ref m_clock);
            }

            if (introduce)
            {
                Introduce(West.Scene, East.Scene);
                Introduce(East.Scene, West.Scene);
            }
        }

        public void Dispose()
        {
            West.Dispose();
            East.Dispose();
        }

        /// <summary>The clock the regions' copies run on, in milliseconds.</summary>
        public long Now
        {
            get { return Interlocked.Read(ref m_clock); }
        }

        public void Advance(long milliseconds)
        {
            Interlocked.Add(ref m_clock, milliseconds);
        }

        public static int Port(Scene scene)
        {
            return (int)((BaseHttpServer)scene.CommsManager.HttpServer).Port;
        }

        /// <summary>One step of the region's timer, finished: what is due is sent and the answers are taken.</summary>
        public static void Pump(Scene scene)
        {
            scene.AccessCopyService.PumpAsync().GetAwaiter().GetResult();
        }

        /// <summary>The grid's record of a region, as a neighbour is told of it.</summary>
        public static RegionInfo Record(Scene scene)
        {
            return new RegionInfo
            {
                ExternalHostName = scene.RegionInfo.ExternalHostName,
                InternalEndPoint = scene.RegionInfo.InternalEndPoint,
                HttpPort = scene.RegionInfo.HttpPort,
                OutsideIP = scene.RegionInfo.ExternalHostName,
                RegionID = scene.RegionInfo.RegionID,
                RegionLocX = scene.RegionInfo.RegionLocX,
                RegionLocY = scene.RegionInfo.RegionLocY,
            };
        }

        /// <summary>Tells <paramref name="told"/> that <paramref name="up"/> is a registered neighbour that is up: the grid's record names it, and the up message is the one a neighbour sends.</summary>
        public void Introduce(Scene told, Scene up)
        {
            RegionInfo record = Record(up);
            if (!m_gridRecords.TryGetValue(told, out List<SimpleRegionInfo> records))
                m_gridRecords[told] = records = new List<SimpleRegionInfo>();
            records.RemoveAll(r => r.RegionHandle == record.RegionHandle);
            records.Add(record);
            told.SurroundingRegions.Registered = new RegisteredRegions(() => new List<SimpleRegionInfo>(records));

            Announce(told, up, "regionup");
        }

        /// <summary>The message a region sends its neighbours: <c>regionup</c>, <c>heartbeat</c> or <c>regiondown</c>.</summary>
        public void Announce(Scene told, Scene about, string kind)
        {
            RegionInfo record = Record(about);
            using (HttpClient http = new HttpClient())
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + Port(told) + "/region2/" + kind))
            {
                request.Headers.TryAddWithoutValidation("Authorization", Util.GenerateHttpAuthorization(GridKey));
                request.Content = new ByteArrayContent(OSDParser.SerializeLLSDBinary(record.PackRegionInfoData()));
                using (HttpResponseMessage response = http.SendAsync(request).GetAwaiter().GetResult())
                {
                    if ((int)response.StatusCode != 200)
                        throw new InvalidOperationException("The " + kind + " message was answered " + (int)response.StatusCode);
                }
            }
        }

        /// <summary>A position in the west region's band that faces the east region: the last cell of its east edge, <see cref="AccessCopyWorld.Y"/> along it, as the east region's holder asks about it.</summary>
        public Vector3d OverWestsBand(float z = AccessCopyWorld.Z)
        {
            return West.Global(253.5f, AccessCopyWorld.Y, z);
        }

        /// <summary>A position in the east region's band that faces the west region: the first cell of its west edge.</summary>
        public Vector3d OverEastsBand(float z = AccessCopyWorld.Z)
        {
            return East.Global(1.5f, AccessCopyWorld.Y, z);
        }
    }
}
