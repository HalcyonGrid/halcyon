/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using Chattel;
using Chattel.Stratus;
using LibreMetaverse;
using LibreMetaverse.Packets;
using log4net;
using Halcyon.Configuration;

namespace Halcyon.Framework
{
    /// <summary>
    /// The simulator's access to assets. Reads and writes go to the asset servers through
    /// Chattel; nothing is cached here.
    /// </summary>
    /// <remarks>
    /// This replaces the AssetStore / IAssetServer / IAssetReceiver arrangement. That design
    /// remembered for five minutes that an asset was missing, so an asset uploaded through one
    /// simulator could stay invisible to another, and (in the Cloud Files client) it answered
    /// reads from a write that had not yet succeeded. Assets are immutable and the asset
    /// servers are the source of truth, so every request is simply made.
    ///
    /// Chattel can keep a local on-disk copy of everything it reads and writes. That is a cache
    /// under another name, so it is off unless [Assets] LocalStoragePath is set. With local
    /// storage and no asset_server_url, the simulator runs with assets on local disk only, which
    /// suits development and tests.
    /// </remarks>
    public sealed class AssetStore
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private readonly ChattelReader m_reader;
        private readonly ChattelWriter m_writer;

        /// <param name="readConfiguration">Where assets are read from.</param>
        /// <param name="writeConfiguration">Where assets are written to. Usually the same.</param>
        public AssetStore(ChattelConfiguration readConfiguration, ChattelConfiguration writeConfiguration)
        {
            m_reader = new ChattelReader(readConfiguration);
            m_writer = new ChattelWriter(writeConfiguration);
        }

        public AssetStore(ChattelConfiguration configuration)
            : this(configuration, configuration)
        {
        }

        /// <summary>
        /// Builds the store from Halcyon.ini.
        /// </summary>
        /// <remarks>
        /// [Network] asset_server_url is one of
        ///   whip://password@host:port
        ///   R:whip://password@host:port,W:whip://password@host:port   (read from one, write to another)
        /// [Assets] LocalStoragePath, WriteCacheFile and WriteCacheRecordCount are optional and
        /// are passed to Chattel as they are.
        /// </remarks>
        public static AssetStore FromConfig(IConfigSource source)
        {
            IConfig network = source.Configs["Network"];
            IConfig assets = source.Configs["Assets"];

            string url = network != null ? network.GetString("asset_server_url", String.Empty) : String.Empty;
            string localStoragePath = assets != null ? assets.GetString("LocalStoragePath", String.Empty) : String.Empty;
            string writeCacheFile = assets != null ? assets.GetString("WriteCacheFile", String.Empty) : String.Empty;
            uint writeCacheRecords = assets != null ? (uint)assets.GetInt("WriteCacheRecordCount", 0) : 0;
            List<AssetFilter> notSentToAssetServer = ParseUploadExclusions(assets != null ? assets.GetString("NotSentToAssetServer", String.Empty) : String.Empty);

            if (String.IsNullOrEmpty(localStoragePath))
                localStoragePath = null;
            if (String.IsNullOrEmpty(writeCacheFile) || localStoragePath == null)
                writeCacheFile = null;

            if (String.IsNullOrEmpty(url))
            {
                if (localStoragePath == null)
                    throw new Exception("No asset storage configured: set [Network] asset_server_url, or [Assets] LocalStoragePath for local-only assets");

                m_log.Warn("[ASSETS]: No asset_server_url set; assets are kept only in local storage at " + localStoragePath);
                if (notSentToAssetServer.Count > 0)
                    m_log.Warn("[ASSETS]: [Assets] NotSentToAssetServer is ignored: there is no asset server to keep assets off");
                Directory.CreateDirectory(localStoragePath);
                return new AssetStore(new ChattelConfiguration(localStoragePath));
            }

            if (notSentToAssetServer.Count > 0 && localStoragePath == null)
                throw new Exception("[Assets] NotSentToAssetServer keeps assets only in local storage, so it needs [Assets] LocalStoragePath");

            if (localStoragePath != null)
                Directory.CreateDirectory(localStoragePath);

            Chattel.IAssetServer readServer;
            Chattel.IAssetServer writeServer;
            ParseServers(url, out readServer, out writeServer);

            ChattelConfiguration readConfiguration = new ChattelConfiguration(localStoragePath, writeCacheFile, writeCacheRecords, readServer);
            ChattelConfiguration writeConfiguration = ReferenceEquals(readServer, writeServer)
                ? readConfiguration
                : new ChattelConfiguration(localStoragePath, writeCacheFile, writeCacheRecords, writeServer);

            if (notSentToAssetServer.Count > 0)
            {
                writeConfiguration.SetUploadExclusions(writeServer, notSentToAssetServer);
                m_log.Warn("[ASSETS]: Assets matching [Assets] NotSentToAssetServer (" + assets.GetString("NotSentToAssetServer", String.Empty) +
                    ") are kept only in local storage at " + localStoragePath + ": other regions, Aperture and the asset server will not have them.");
            }

            return new AssetStore(readConfiguration, writeConfiguration);
        }

        /// <summary>
        /// Reads [Assets] NotSentToAssetServer: a comma-separated list of filters, an asset matching any one is not sent to the
        /// asset server. A filter is <c>local</c> or <c>temporary</c> (the asset's flag of that name), or both joined by
        /// <c>+</c> (<c>local+temporary</c>: an asset with both flags). Case does not matter; empty is no filter.
        /// </summary>
        /// <exception cref="Exception">A filter is not one of those.</exception>
        public static List<AssetFilter> ParseUploadExclusions(string text)
        {
            List<AssetFilter> filters = new List<AssetFilter>();
            if (String.IsNullOrWhiteSpace(text))
                return filters;

            foreach (string item in text.Split(','))
            {
                string trimmed = item.Trim();
                if (trimmed.Length == 0)
                    continue;

                AssetFilter filter = new AssetFilter();
                foreach (string flag in trimmed.Split('+'))
                {
                    switch (flag.Trim().ToLowerInvariant())
                    {
                        case "local":
                            filter.LocalFilter = true;
                            break;
                        case "temporary":
                            filter.TemporaryFilter = true;
                            break;
                        default:
                            throw new Exception("[Assets] NotSentToAssetServer: '" + flag.Trim() + "' is not a filter; use local, temporary or local+temporary");
                    }
                }

                filters.Add(filter);
            }

            return filters;
        }

        private static void ParseServers(string url, out Chattel.IAssetServer readServer, out Chattel.IAssetServer writeServer)
        {
            if (!url.Contains(","))
            {
                readServer = writeServer = ParseWhipUrl(url, "asset server");
                return;
            }

            readServer = writeServer = null;

            foreach (string part in url.Split(','))
            {
                string entry = part.Trim();
                if (entry.StartsWith("R:", StringComparison.OrdinalIgnoreCase) && readServer == null)
                    readServer = ParseWhipUrl(entry.Substring(2), "asset read server");
                else if (entry.StartsWith("W:", StringComparison.OrdinalIgnoreCase) && writeServer == null)
                    writeServer = ParseWhipUrl(entry.Substring(2), "asset write server");
                else
                    throw new Exception("Invalid asset_server_url: expected exactly one R: and one W: entry, got '" + url + "'");
            }

            if (readServer == null || writeServer == null)
                throw new Exception("Invalid asset_server_url: expected exactly one R: and one W: entry, got '" + url + "'");
        }

        private static Chattel.IAssetServer ParseWhipUrl(string url, string title)
        {
            // whip://password@host:port
            const string scheme = "whip://";
            if (!url.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
                throw new Exception("Invalid asset server URL '" + url + "': only whip:// is supported");

            string rest = url.Substring(scheme.Length);
            int at = rest.LastIndexOf('@');
            int colon = rest.LastIndexOf(':');
            if (at < 0 || colon < at)
                throw new Exception("Invalid asset server URL: expected whip://password@host:port");

            string password = rest.Substring(0, at);
            string host = rest.Substring(at + 1, colon - at - 1);
            int port = Convert.ToInt32(rest.Substring(colon + 1).TrimEnd('/'));

            return new AssetServerWHIP(title, host, port, password);
        }

        /// <summary>
        /// Fetches an asset, blocking until the asset servers answer. Returns null if the asset
        /// does not exist, the caller is not allowed to have it, or the asset servers cannot be read.
        /// </summary>
        public AssetBase GetAsset(UUID assetID, AssetRequestInfo reqInfo)
        {
            reqInfo.AssetId = assetID;

            AssetBase asset;
            try
            {
                asset = Fetch(assetID);
            }
            catch (Exception e)
            {
                // Chattel throws when no asset server could answer; callers here have only ever had null for that.
                m_log.WarnFormat("[ASSETS]: Error while retrieving asset {0}: {1}", assetID, e.Message);
                return null;
            }

            return IsAssetRetrievalAllowed(asset, reqInfo) ? asset : null;
        }

        /// <summary>
        /// Fetches an asset as <see cref="GetAsset(UUID, AssetRequestInfo)"/> does, but tells a read that <b>failed</b> from an asset that is not there: false when the asset servers could not
        /// answer (<paramref name="asset"/> is then null), true when they did, with <paramref name="asset"/> null if the asset does not exist or may not be handed out. For a caller that must not
        /// take "the store was away" for "no such asset" (the terrain's <c>texturedetail</c>, handoff brief 61, ADR 0043 point 3).
        /// </summary>
        public bool TryGetAsset(UUID assetID, AssetRequestInfo reqInfo, out AssetBase asset)
        {
            reqInfo.AssetId = assetID;

            AssetBase fetched;
            try
            {
                fetched = Fetch(assetID);
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[ASSETS]: Error while retrieving asset {0}: {1}", assetID, e.GetType().Name);
                asset = null;
                return false;
            }

            asset = IsAssetRetrievalAllowed(fetched, reqInfo) ? fetched : null;
            return true;
        }

        /// <summary>
        /// Fetches an asset without blocking the caller. The callback is always invoked exactly
        /// once, on a pool thread, with null if the asset does not exist or may not be handed out.
        /// </summary>
        public void GetAsset(UUID assetID, AssetRequestCallback callback, AssetRequestInfo reqInfo)
        {
            reqInfo.AssetId = assetID;
            reqInfo.Callback = callback;

            ThreadPool.QueueUserWorkItem(delegate
            {
                AssetBase asset = null;

                try
                {
                    asset = Fetch(assetID);

                    if (!IsAssetRetrievalAllowed(asset, reqInfo))
                        asset = null;
                }
                catch (Exception e)
                {
                    m_log.WarnFormat("[ASSETS]: Error while retrieving asset {0}: {1}", assetID, e.Message);
                }

                try
                {
                    callback(assetID, asset);
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[ASSETS]: Asset callback for {0} threw: {1}", assetID, e);
                }
            });
        }

        /// <summary>
        /// Stores an asset. Storing an asset that already exists is not an error: assets are
        /// immutable, so the stored copy is the same data. A script's or a notecard's line endings
        /// are first made "\n" (<see cref="TextAssetLineEndings"/>), in the asset the caller passed.
        /// </summary>
        public void AddAsset(AssetBase asset, AssetRequestInfo reqInfo)
        {
            reqInfo.AssetId = asset.FullID;

            if (!IsAssetStorageAllowed(asset, reqInfo))
            {
                throw new NotSupportedException(String.Format("Not allowing asset storage ID:{0} Type:{1} Source:{2}",
                    asset.ID, asset.Type, reqInfo.Origin));
            }

            // A material is stored only when it passes the one checker (handoff brief 17 stage b, ADR 0042 point 3), from every origin: every observer's viewer parses it. What is stored is Halcyon's own
            // serialisation of the checked values under the same id, never the bytes a client sent (brief 17 review, finding 4). The reason is a fixed phrase, never the document.
            if (!TryCheckAndRewriteMaterial(asset, out string materialReason))
            {
                throw new NotSupportedException(String.Format("Not allowing asset storage ID:{0} Type:{1} Source:{2}: {3}",
                    asset.ID, asset.Type, reqInfo.Origin, materialReason));
            }

            // Scripts and notecards hold "\n" only, whichever path they came in by (HalcyonGrid/halcyon#3, #5).
            asset.Data = TextAssetLineEndings.Normalise(asset.Type, asset.Data);

            Store(asset);
        }

        /// <summary>
        /// Answers a viewer's asset transfer request.
        /// </summary>
        public void AddAssetRequest(IClientAPI userInfo, TransferRequestPacket transferRequest)
        {
            AssetRequestInfo reqInfo = new AssetRequestInfo(transferRequest, userInfo);

            GetAsset(reqInfo.AssetId, delegate(UUID assetId, AssetBase asset) { userInfo.SendAsset(asset, reqInfo); }, reqInfo);
        }

        /// <summary>
        /// Stores the default asset sets (the library textures, sounds, animations, the starter outfit and so on listed by AssetSets.xml). A marker file next to the XML
        /// (in HALCYON_DATA_DIR when set) names the sets already stored, one <c>file</c> value per line, so a start stores the sets the marker does not name: all of them on a
        /// new grid, only a set added to the list since on one that has run before. A marker from an earlier version is an empty file and so names none: every set is
        /// tried once, and an asset the store already holds is kept as it is (the store never replaces one). A set that could not be stored in full is not named, so the next start tries it again.
        /// Nothing is ever deleted.
        /// </summary>
        public void LoadDefaultAssets(string assetSetsXml)
        {
            if (String.IsNullOrEmpty(assetSetsXml) || !File.Exists(assetSetsXml))
            {
                m_log.InfoFormat("[ASSETS]: No default asset set at '{0}'; not loading default assets", assetSetsXml);
                return;
            }

            // Next to the XML, or in HALCYON_DATA_DIR when that is set: the image's /app is read-only, /data is not.
            string marker = String.Equals(Util.dataDir(), ".", StringComparison.Ordinal)
                ? assetSetsXml + ".loaded"
                : Path.Combine(Util.dataDir(), Path.GetFileName(assetSetsXml) + ".loaded");
            HashSet<string> stored = new HashSet<string>(StringComparer.Ordinal);
            if (File.Exists(marker))
            {
                try
                {
                    foreach (string line in File.ReadAllLines(marker))
                    {
                        if (line.Trim().Length > 0)
                            stored.Add(line.Trim());
                    }
                }
                catch (IOException e)
                {
                    m_log.Warn("[ASSETS]: Unable to read '" + marker + "'; storing the default asset sets again (assets already held are kept): " + e.Message);
                }
            }

            int added = 0;
            int failed = 0;
            new Halcyon.Framework.AssetLoader.Filesystem.AssetLoaderFileSystem().ForEachDefaultXmlAssetSet(assetSetsXml, set => !stored.Contains(set), delegate(string set, List<AssetBase> assets)
            {
                m_log.InfoFormat("[ASSETS]: Storing the default asset set '{0}'", set);
                bool complete = true;
                foreach (AssetBase asset in assets)
                {
                    try
                    {
                        // An asset with no data (its file is missing) is not stored: the store never replaces an asset, so an empty one would shut out the real one.
                        if (asset.Data == null)
                            throw new FileNotFoundException("its data file is missing");

                        // The operator's own files, but one rule for a material: it passes the check on every path (ADR 0042 point 3). A set that cannot be stored in full is retried at the next start.
                        if (!TryCheckAndRewriteMaterial(asset, out string materialReason))
                            throw new NotSupportedException(materialReason);

                        Store(asset);
                    }
                    catch (Exception e)
                    {
                        complete = false;
                        failed++;
                        m_log.WarnFormat("[ASSETS]: Could not store default asset {0} '{1}': {2}", asset.FullID, asset.Name, e.Message);
                    }
                }

                if (complete)
                {
                    stored.Add(set);
                    added++;
                }
            });

            if (failed > 0)
                m_log.WarnFormat("[ASSETS]: {0} default assets could not be stored; their sets will be retried at the next start", failed);

            if (added == 0)
            {
                if (failed == 0)
                    m_log.Info("[ASSETS]: Default assets already loaded (every set is named in the marker file)");
                return;
            }

            try
            {
                string[] lines = new string[stored.Count];
                stored.CopyTo(lines);
                Array.Sort(lines, StringComparer.Ordinal);
                File.WriteAllLines(marker, lines);
            }
            catch (Exception e)
            {
                m_log.Error("[ASSETS]: Unable to write '" + marker + "' to mark default assets as loaded", e);
            }
        }

        private AssetBase Fetch(UUID assetID)
        {
            if (assetID == UUID.Zero)
                return null;

            // Chattel calls the handler before returning, on this thread. How long it took is Chattel's own metric (chattel.asset.duration).
            StratusAsset found = null;
            m_reader.GetAssetAsync(assetID.Guid, delegate(StratusAsset asset) { found = asset; });

            if (found == null)
                return null;

            return ToAssetBase(found);
        }

        private void Store(AssetBase asset)
        {
            try
            {
                m_writer.PutAssetSync(ToStratusAsset(asset));
            }
            catch (AssetExistsException)
            {
                // Assets are immutable: a copy already stored is a success (Chattel counts it as outcome "exists").
            }
            catch (AggregateException e)
            {
                bool alreadyPresent = true;
                foreach (Exception inner in e.Flatten().InnerExceptions)
                {
                    if (!(inner is AssetExistsException))
                        alreadyPresent = false;
                }

                if (!alreadyPresent)
                    throw new AssetServerException("Could not store asset " + asset.FullID + ": " + e.Flatten().InnerExceptions[0].Message, e);
            }
        }

        /// <summary>
        /// Object assets hold whole builds, and scripts and notecards hold their source. A viewer
        /// asking for one directly over the network does not get it; they are only handed out
        /// through the inventory paths that check permissions.
        /// </summary>
        private static bool IsAssetRetrievalAllowed(AssetBase asset, AssetRequestInfo requestInfo)
        {
            if (asset == null)
                return true;

            if (asset.Type == (sbyte)AssetType.Object &&
                requestInfo.Origin == AssetRequestInfo.RequestOrigin.SRC_NET)
            {
                m_log.WarnFormat("Not allowing access to OBJECT asset {0} from SRC_NET", requestInfo.AssetId);
                return false;
            }

            if ((asset.Type == (sbyte)AssetType.LSLText || asset.Type == (sbyte)AssetType.Notecard) &&
                requestInfo.Origin == AssetRequestInfo.RequestOrigin.SRC_NET &&
                (requestInfo.NetSource != AssetRequestInfo.NetSourceType.LLTST_SIM_INV_ITEM &&
                requestInfo.NetSource != AssetRequestInfo.NetSourceType.LLTST_SIM_ESTATE))
            {
                m_log.WarnFormat("Not allowing access to LSLText or asset {0} from SRC_NET and LLTST_ASSET", requestInfo.AssetId);
                return false;
            }

            return true;
        }

        private static bool IsAssetStorageAllowed(AssetBase asset, AssetRequestInfo requestInfo)
        {
            if (asset == null)
                return false;

            if (asset.Type == (sbyte)AssetType.Object &&
                requestInfo.Origin == AssetRequestInfo.RequestOrigin.SRC_NET)
            {
                return false;
            }

            return true;
        }

        /// <summary>The viewers' asset types for a glTF scene and a glTF binary (<c>LLAssetType::AT_GLTF</c>, <c>AT_GLTF_BIN</c>): the viewer's scene features, which no Halcyon path takes (ADR 0042 point 3).</summary>
        public const sbyte GltfSceneAssetType = 58;
        public const sbyte GltfBinaryAssetType = 59;

        /// <summary>
        /// The material asset rule (ADR 0042 point 3): an asset of type 57 passes <see cref="Halcyon.Framework.Materials.GltfMaterialDocument"/>, and the glTF scene and binary types (58 and 59) are not stored at
        /// all. Any other type is not looked at. The reason is a fixed phrase.
        /// </summary>
        public static bool IsMaterialStorageAllowed(AssetBase asset, out string reason)
        {
            reason = null;
            if (asset == null)
                return true;

            if (asset.Type == (sbyte)AssetType.Material)
                return Halcyon.Framework.Materials.GltfMaterialDocument.TryReadAsset(asset.Data, out _, out reason);

            if (asset.Type == GltfSceneAssetType || asset.Type == GltfBinaryAssetType)
            {
                reason = "glTF scene assets are not stored";
                return false;
            }

            return true;
        }

        /// <summary>
        /// <see cref="IsMaterialStorageAllowed"/>, and for an asset of type 57 that passes, the asset's data becomes <see cref="Halcyon.Framework.Materials.GltfMaterialDocument.ToAssetBytes"/> of the checked values (the same id):
        /// the store keeps what Halcyon writes, so nothing over 2048 bytes of JSON, no name, sampler, unknown extension or extras reaches an observer's parser, whichever path stored the material.
        /// </summary>
        private static bool TryCheckAndRewriteMaterial(AssetBase asset, out string reason)
        {
            reason = null;
            if (asset != null && asset.Type == (sbyte)AssetType.Material)
            {
                if (!Halcyon.Framework.Materials.GltfMaterialDocument.TryReadAsset(asset.Data, out Halcyon.Framework.Materials.GltfMaterialValues values, out reason))
                    return false;
                asset.Data = Halcyon.Framework.Materials.GltfMaterialDocument.ToAssetBytes(values);
                return true;
            }
            return IsMaterialStorageAllowed(asset, out reason);
        }

        private static AssetBase ToAssetBase(StratusAsset stored)
        {
            AssetBase asset = new AssetBase();

            asset.FullID = new UUID(stored.Id);
            asset.Name = stored.Name;
            asset.Description = stored.Description;
            asset.Type = stored.Type;
            asset.Local = stored.Local;
            asset.Temporary = stored.Temporary;
            asset.Data = stored.Data;
            asset.Metadata.CreationDate = stored.CreateTime;

            return asset;
        }

        private static StratusAsset ToStratusAsset(AssetBase asset)
        {
            return new StratusAsset
            {
                Id = asset.FullID.Guid,
                Name = asset.Name ?? String.Empty,
                Description = asset.Description ?? String.Empty,
                Type = asset.Type,
                Local = asset.Local,
                Temporary = asset.Temporary,
                Data = asset.Data,
                CreateTime = asset.Metadata.CreationDate,
            };
        }
    }
}
