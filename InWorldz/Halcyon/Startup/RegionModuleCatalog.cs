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

namespace OpenSim
{
    /// <summary>
    /// A region module the simulator knows how to create, and the name operators use for it
    /// in configuration.
    /// </summary>
    public sealed class RegionModuleEntry
    {
        /// <summary>The key of the optional <c>[Modules] Setup_&lt;Id&gt;</c> setting for this module.</summary>
        public readonly string Id;
        public readonly Type Type;

        public RegionModuleEntry(string id, Type type)
        {
            Id = id;
            Type = type;
        }
    }

    /// <summary>
    /// Every region module a simulator loads, in one place.
    /// </summary>
    /// <remarks>
    /// This list replaces run-time discovery (Mono.Addins manifests, and a scan of every DLL in
    /// the working directory for IRegionModule classes). A module that is not listed here does
    /// not run. Most modules still decide for themselves, from their own configuration section,
    /// whether to do anything once loaded.
    /// </remarks>
    public static class RegionModuleCatalog
    {
        /// <summary>
        /// Modules implementing ISharedRegionModule (one instance for the simulator) or
        /// INonSharedRegionModule (one instance per region).
        /// </summary>
        public static readonly RegionModuleEntry[] RegionModules =
        {
            new RegionModuleEntry("OpenSim.Region.CoreModules.Agent.SceneView.SceneViewModule", typeof(OpenSim.Region.CoreModules.Agent.SceneView.SceneViewModule)),
            new RegionModuleEntry("OpenSim.Region.CoreModules.Capabilities.AgentPreferencesModule", typeof(OpenSim.Region.CoreModules.Capabilities.AgentPreferencesModule)),
            new RegionModuleEntry("OpenSim.Region.CoreModules.Capabilities.AssetCapsModule", typeof(OpenSim.Region.CoreModules.Capabilities.AssetCapsModule)),
            new RegionModuleEntry("OpenSim.Region.CoreModules.Capabilities.AssortedCapsModule", typeof(OpenSim.Region.CoreModules.Capabilities.AssortedCapsModule)),
            new RegionModuleEntry("OpenSim.Region.CoreModules.Capabilities.CapabilitiesModule", typeof(OpenSim.Region.CoreModules.Capabilities.CapabilitiesModule)),
            new RegionModuleEntry("OpenSim.Region.CoreModules.Capabilities.EventQueueGetModule", typeof(OpenSim.Region.CoreModules.Capabilities.EventQueueGetModule)),
            new RegionModuleEntry("GroupCapsModule", typeof(OpenSim.Region.CoreModules.Capabilities.GroupCapsModule)),
            new RegionModuleEntry("OpenSim.Region.CoreModules.Capabilities.InventoryCapsModule", typeof(OpenSim.Region.CoreModules.Capabilities.InventoryCapsModule)),
            new RegionModuleEntry("OpenSim.Region.CoreModules.Capabilities.InventoryServiceModule", typeof(OpenSim.Region.CoreModules.Capabilities.InventoryServiceModule)),
            new RegionModuleEntry("OpenSim.Region.CoreModules.Capabilities.MeshUploadFlagModule", typeof(OpenSim.Region.CoreModules.Capabilities.MeshUploadFlagModule)),
            new RegionModuleEntry("RegionConsoleModule", typeof(OpenSim.Region.CoreModules.Capabilities.RegionConsoleModule)),
            new RegionModuleEntry("RenderMaterialsModule", typeof(OpenSim.Region.CoreModules.Capabilities.RenderMaterialsModule)),
            new RegionModuleEntry("OpenSim.Region.CoreModules.Capabilities.SeedCapModule", typeof(OpenSim.Region.CoreModules.Capabilities.SeedCapModule)),
            new RegionModuleEntry("OpenSim.Region.CoreModules.Capabilities.SimulatorFeaturesModule", typeof(OpenSim.Region.CoreModules.Capabilities.SimulatorFeaturesModule)),
            new RegionModuleEntry("PlusParcelModule", typeof(OpenSim.Region.CoreModules.Plus.PlusParcelModule)),
            new RegionModuleEntry("UrlModule", typeof(OpenSim.Region.CoreModules.Scripting.LSLHttp.UrlModule)),
            new RegionModuleEntry("LocalUserServicesConnector", typeof(OpenSim.Region.CoreModules.ServiceConnectors.User.LocalUserServicesConnector)),
            new RegionModuleEntry("RemoteUserServicesConnector", typeof(OpenSim.Region.CoreModules.ServiceConnectors.User.RemoteUserServicesConnector)),
            new RegionModuleEntry("EnvironmentModule", typeof(OpenSim.Region.CoreModules.World.LightShare.EnvironmentModule)),
            new RegionModuleEntry("MoapModule", typeof(OpenSim.Region.CoreModules.World.Media.Moap.MoapModule)),
            new RegionModuleEntry("OpenSim.Region.CoreModules.Capabilities.TaskInventoryCapsModule", typeof(OpenSim.Region.CoreModules.Capabilities.TaskInventoryCapsModule)),
            new RegionModuleEntry("TerrainModule", typeof(OpenSim.Region.CoreModules.World.Terrain.TerrainModule)),
            new RegionModuleEntry("WorldMapModule", typeof(OpenSim.Region.CoreModules.World.WorldMap.WorldMapModule)),
            new RegionModuleEntry("FlexiGroups", typeof(OpenSim.Region.OptionalModules.Avatar.FlexiGroups.FlexiGroupsModule)),
            new RegionModuleEntry("XmlRpcGroupsMessaging", typeof(OpenSim.Region.OptionalModules.Avatar.FlexiGroups.XmlRpcGroupsMessaging)),
            new RegionModuleEntry("FriendPermissions", typeof(OpenSim.Region.OptionalModules.Avatar.FriendPermissions.FriendPermissionsModule)),
            new RegionModuleEntry("AvatarRemoteCommandModule", typeof(InWorldz.ApplicationPlugins.AvatarRemoteCommandModule.AvatarRemoteCommandModule)),
            new RegionModuleEntry("ChatFilterModule", typeof(InWorldz.ApplicationPlugins.ChatFilterModule.ChatFilterModule)),
            new RegionModuleEntry("InWorldzChatLogModule", typeof(InWorldz.ApplicationPlugins.ChatLog.InWorldzChatLogModule)),
            new RegionModuleEntry("GuestModule", typeof(InWorldz.ApplicationPlugins.GuestModule.GuestModule)),
            new RegionModuleEntry("InWorldzPhloxEngine", typeof(InWorldz.Phlox.Engine.EngineInterface)),
            new RegionModuleEntry("InWorldzThoosa", typeof(InWorldz.Region.Data.Thoosa.ThoosaModule)),
            new RegionModuleEntry("InWorldzVivoxVoice", typeof(InWorldz.VivoxVoice.VivoxVoiceModule)),
            new RegionModuleEntry("MOSESFreeSwitchVoice", typeof(MOSES.FreeSwitchVoice.FreeSwitchVoiceModule)),
        };

        /// <summary>
        /// Modules implementing the older IRegionModule interface. Each is created once per
        /// region unless it reports itself as shared.
        /// </summary>
        public static readonly Type[] LegacyRegionModules =
        {
            typeof(OpenSim.Client.Linden.LLProxyLoginModule),
            typeof(OpenSim.Client.Linden.LLStandaloneLoginModule),
            typeof(OpenSim.Region.CoreModules.Agent.AssetTransaction.AssetTransactionModule),
            typeof(OpenSim.Region.CoreModules.Agent.BotManager.BotManager),
            typeof(OpenSim.Region.CoreModules.Agent.IPBan.IPBanModule),
            typeof(OpenSim.Region.CoreModules.Agent.TextureDownload.TextureDownloadModule),
            typeof(OpenSim.Region.CoreModules.Agent.TextureSender.J2KDecoderModule),
            typeof(OpenSim.Region.CoreModules.Agent.Xfer.XferModule),
            typeof(OpenSim.Region.CoreModules.Avatar.AvatarFactory.AvatarFactoryModule),
            typeof(OpenSim.Region.CoreModules.Avatar.Chat.ChatModule),
            typeof(OpenSim.Region.CoreModules.Avatar.Combat.CombatModule.CombatModule),
            typeof(OpenSim.Region.CoreModules.Avatar.Currency.AvatarCurrency),
            typeof(OpenSim.Region.CoreModules.Avatar.Dialog.DialogModule),
            typeof(OpenSim.Region.CoreModules.Avatar.Friends.FriendsModule),
            typeof(OpenSim.Region.CoreModules.Avatar.Gestures.GesturesModule),
            typeof(OpenSim.Region.CoreModules.Avatar.Gods.GodsModule),
            typeof(OpenSim.Region.CoreModules.Avatar.Groups.GroupsModule),
            typeof(OpenSim.Region.CoreModules.Avatar.InstantMessage.InstantMessageModule),
            typeof(OpenSim.Region.CoreModules.Avatar.InstantMessage.MessageTransferModule),
            typeof(OpenSim.Region.CoreModules.Avatar.InstantMessage.OfflineMessageModule),
            typeof(OpenSim.Region.CoreModules.Avatar.InstantMessage.PresenceModule),
            typeof(OpenSim.Region.CoreModules.Avatar.Inventory.Archiver.InventoryArchiverModule),
            typeof(OpenSim.Region.CoreModules.Avatar.Inventory.Transfer.InventoryTransferModule),
            typeof(OpenSim.Region.CoreModules.Avatar.Lure.LureModule),
            typeof(OpenSim.Region.CoreModules.Avatar.MuteList.MuteListModule),
            typeof(OpenSim.Region.CoreModules.Avatar.Profiles.AvatarProfilesModule),
            typeof(OpenSim.Region.CoreModules.Avatar.Search.AvatarSearchModule),
            typeof(OpenSim.Region.CoreModules.Avatar.Vegetation.VegetationModule),
            typeof(OpenSim.Region.CoreModules.CloudModule),
            typeof(OpenSim.Region.CoreModules.Scripting.DynamicTexture.DynamicTextureModule),
            typeof(OpenSim.Region.CoreModules.Scripting.EmailModules.EmailModule),
            typeof(OpenSim.Region.CoreModules.Scripting.EmailModules.GetEmailModule),
            typeof(OpenSim.Region.CoreModules.Scripting.HttpRequest.HttpRequestModule),
            typeof(OpenSim.Region.CoreModules.Scripting.LoadImageURL.LoadImageURLModule),
            typeof(OpenSim.Region.CoreModules.Scripting.RegionReady.RegionReady),
            typeof(OpenSim.Region.CoreModules.Scripting.VectorRender.VectorRenderModule),
            typeof(OpenSim.Region.CoreModules.Scripting.WorldComm.WorldCommModule),
            typeof(OpenSim.Region.CoreModules.Scripting.XMLRPC.XMLRPCModule),
            typeof(OpenSim.Region.CoreModules.ServiceConnectors.Interregion.LocalInterregionComms),
            typeof(OpenSim.Region.CoreModules.ServiceConnectors.Interregion.RESTInterregionComms),
            typeof(OpenSim.Region.CoreModules.SunModule),
            typeof(OpenSim.Region.CoreModules.WindModule),
            typeof(OpenSim.Region.CoreModules.World.Archiver.ArchiverModule),
            typeof(OpenSim.Region.CoreModules.World.Estate.EstateManagementModule),
            typeof(OpenSim.Region.CoreModules.World.Land.LandManagementModule),
            typeof(OpenSim.Region.CoreModules.World.Permissions.PermissionsModule),
            typeof(OpenSim.Region.CoreModules.World.Serializer.SerializerModule),
            typeof(OpenSim.Region.CoreModules.World.Sound.SoundModule),
            typeof(OpenSim.Region.CoreModules.World.WorldMap.MapSearchModule),
            typeof(OpenSim.Region.OptionalModules.Avatar.Concierge.ConciergeModule),
            typeof(OpenSim.Region.OptionalModules.Scripting.XmlRpcGridRouterModule.XmlRpcGridRouter),
            typeof(OpenSim.Region.OptionalModules.Scripting.XmlRpcRouterModule.XmlRpcRouter),
            typeof(OpenSim.Region.OptionalModules.World.TreePopulator.TreePopulatorModule),
            typeof(OpenSimProfile.Modules.OpenProfile.OpenProfileModule),
        };
    }
}
