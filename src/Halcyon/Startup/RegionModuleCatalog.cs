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

namespace Halcyon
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
            new RegionModuleEntry("Halcyon.Region.CoreModules.Agent.SceneView.SceneViewModule", typeof(Halcyon.Region.CoreModules.Agent.SceneView.SceneViewModule)),
            new RegionModuleEntry("Halcyon.Region.CoreModules.Capabilities.AgentPreferencesModule", typeof(Halcyon.Region.CoreModules.Capabilities.AgentPreferencesModule)),
            new RegionModuleEntry("Halcyon.Region.CoreModules.Capabilities.AssetCapsModule", typeof(Halcyon.Region.CoreModules.Capabilities.AssetCapsModule)),
            new RegionModuleEntry("Halcyon.Region.CoreModules.Capabilities.AssortedCapsModule", typeof(Halcyon.Region.CoreModules.Capabilities.AssortedCapsModule)),
            new RegionModuleEntry("Halcyon.Region.CoreModules.Capabilities.CapabilitiesModule", typeof(Halcyon.Region.CoreModules.Capabilities.CapabilitiesModule)),
            new RegionModuleEntry("Halcyon.Region.CoreModules.Capabilities.EventQueueGetModule", typeof(Halcyon.Region.CoreModules.Capabilities.EventQueueGetModule)),
            new RegionModuleEntry("GroupCapsModule", typeof(Halcyon.Region.CoreModules.Capabilities.GroupCapsModule)),
            new RegionModuleEntry("Halcyon.Region.CoreModules.Capabilities.InventoryCapsModule", typeof(Halcyon.Region.CoreModules.Capabilities.InventoryCapsModule)),
            new RegionModuleEntry("Halcyon.Region.CoreModules.Capabilities.InventoryServiceModule", typeof(Halcyon.Region.CoreModules.Capabilities.InventoryServiceModule)),
            new RegionModuleEntry("Halcyon.Region.CoreModules.Capabilities.MeshUploadFlagModule", typeof(Halcyon.Region.CoreModules.Capabilities.MeshUploadFlagModule)),
            new RegionModuleEntry("RegionConsoleModule", typeof(Halcyon.Region.CoreModules.Capabilities.RegionConsoleModule)),
            new RegionModuleEntry("RenderMaterialsModule", typeof(Halcyon.Region.CoreModules.Capabilities.RenderMaterialsModule)),
            new RegionModuleEntry("Halcyon.Region.CoreModules.Capabilities.SeedCapModule", typeof(Halcyon.Region.CoreModules.Capabilities.SeedCapModule)),
            new RegionModuleEntry("Halcyon.Region.CoreModules.Capabilities.SimulatorFeaturesModule", typeof(Halcyon.Region.CoreModules.Capabilities.SimulatorFeaturesModule)),
            new RegionModuleEntry("PlusParcelModule", typeof(Halcyon.Region.CoreModules.Plus.PlusParcelModule)),
            new RegionModuleEntry("UrlModule", typeof(Halcyon.Region.CoreModules.Scripting.LSLHttp.UrlModule)),
            new RegionModuleEntry("EnvironmentModule", typeof(Halcyon.Region.CoreModules.World.LightShare.EnvironmentModule)),
            new RegionModuleEntry("ExtEnvironmentModule", typeof(Halcyon.Region.CoreModules.World.LightShare.ExtEnvironmentModule)),
            new RegionModuleEntry("SettingsCapsModule", typeof(Halcyon.Region.CoreModules.Capabilities.SettingsCapsModule)),
            new RegionModuleEntry("MaterialCapsModule", typeof(Halcyon.Region.CoreModules.Capabilities.MaterialCapsModule)),
            new RegionModuleEntry("ModifyMaterialParamsModule", typeof(Halcyon.Region.CoreModules.Capabilities.ModifyMaterialParamsModule)),
            new RegionModuleEntry("TerrainModifyRegionModule", typeof(Halcyon.Region.CoreModules.Capabilities.TerrainModifyRegionModule)),
            new RegionModuleEntry("MoapModule", typeof(Halcyon.Region.CoreModules.World.Media.Moap.MoapModule)),
            new RegionModuleEntry("AgentProfileModule", typeof(Halcyon.Region.CoreModules.Avatar.Profiles.AgentProfileModule)),
            new RegionModuleEntry("DisplayNamesModule", typeof(Halcyon.Region.CoreModules.Avatar.DisplayNames.DisplayNamesModule)),
            new RegionModuleEntry("EstateCapsModule", typeof(Halcyon.Region.CoreModules.World.Estate.EstateCapsModule)),
            new RegionModuleEntry("ResourceCapsModule", typeof(Halcyon.Region.CoreModules.Capabilities.ResourceCapsModule)),
            new RegionModuleEntry("LslSyntaxModule", typeof(Halcyon.Scripting.LslSyntax.LslSyntaxModule)),
            new RegionModuleEntry("Halcyon.Region.CoreModules.Capabilities.TaskInventoryCapsModule", typeof(Halcyon.Region.CoreModules.Capabilities.TaskInventoryCapsModule)),
            new RegionModuleEntry("TerrainModule", typeof(Halcyon.Region.CoreModules.World.Terrain.TerrainModule)),
            new RegionModuleEntry("WorldMapModule", typeof(Halcyon.Region.CoreModules.World.WorldMap.WorldMapModule)),
            new RegionModuleEntry("FlexiGroups", typeof(Halcyon.Region.OptionalModules.Avatar.FlexiGroups.FlexiGroupsModule)),
            new RegionModuleEntry("XmlRpcGroupsMessaging", typeof(Halcyon.Region.OptionalModules.Avatar.FlexiGroups.XmlRpcGroupsMessaging)),
            new RegionModuleEntry("FriendPermissions", typeof(Halcyon.Region.OptionalModules.Avatar.FriendPermissions.FriendPermissionsModule)),
            new RegionModuleEntry("AvatarRemoteCommandModule", typeof(Halcyon.ApplicationPlugins.AvatarRemoteCommandModule.AvatarRemoteCommandModule)),
            new RegionModuleEntry("ChatFilterModule", typeof(Halcyon.ApplicationPlugins.ChatFilterModule.ChatFilterModule)),
            new RegionModuleEntry("ChatLogModule", typeof(Halcyon.ApplicationPlugins.ChatLog.ChatLogModule)),
            new RegionModuleEntry("GuestModule", typeof(Halcyon.ApplicationPlugins.GuestModule.GuestModule)),
            new RegionModuleEntry("PhloxEngine", typeof(Halcyon.Scripting.EngineInterface)),
            new RegionModuleEntry("Thoosa", typeof(Halcyon.Region.Data.Thoosa.ThoosaModule)),
            new RegionModuleEntry("VivoxVoice", typeof(Halcyon.VivoxVoice.VivoxVoiceModule)),
            new RegionModuleEntry("MOSESFreeSwitchVoice", typeof(MOSES.FreeSwitchVoice.FreeSwitchVoiceModule)),
        };

        /// <summary>
        /// Modules implementing the older IRegionModule interface. Each is created once per
        /// region unless it reports itself as shared.
        /// </summary>
        public static readonly Type[] LegacyRegionModules =
        {
            typeof(Halcyon.Client.Linden.LLProxyLoginModule),
            typeof(Halcyon.Region.CoreModules.Agent.AssetTransaction.AssetTransactionModule),
            typeof(Halcyon.Region.CoreModules.Agent.BotManager.BotManager),
            typeof(Halcyon.Region.CoreModules.Agent.IPBan.IPBanModule),
            typeof(Halcyon.Region.CoreModules.Agent.TextureDownload.TextureDownloadModule),
            typeof(Halcyon.Region.CoreModules.Agent.TextureSender.J2KDecoderModule),
            typeof(Halcyon.Region.CoreModules.Agent.Xfer.XferModule),
            typeof(Halcyon.Region.CoreModules.Avatar.AvatarFactory.AvatarFactoryModule),
            typeof(Halcyon.Region.CoreModules.Avatar.Chat.ChatModule),
            typeof(Halcyon.Region.CoreModules.Avatar.Combat.CombatModule.CombatModule),
            typeof(Halcyon.Region.CoreModules.Avatar.Currency.AvatarCurrency),
            typeof(Halcyon.Region.CoreModules.Avatar.Dialog.DialogModule),
            typeof(Halcyon.Region.CoreModules.Avatar.Friends.FriendsModule),
            typeof(Halcyon.Region.CoreModules.Avatar.Gestures.GesturesModule),
            typeof(Halcyon.Region.CoreModules.Avatar.Gods.GodsModule),
            typeof(Halcyon.Region.CoreModules.Avatar.InstantMessage.InstantMessageModule),
            typeof(Halcyon.Region.CoreModules.Avatar.InstantMessage.MessageTransferModule),
            typeof(Halcyon.Region.CoreModules.Avatar.InstantMessage.OfflineMessageModule),
            typeof(Halcyon.Region.CoreModules.Avatar.InstantMessage.PresenceModule),
            typeof(Halcyon.Region.CoreModules.Avatar.Inventory.Transfer.InventoryTransferModule),
            typeof(Halcyon.Region.CoreModules.Avatar.Lure.LureModule),
            typeof(Halcyon.Region.CoreModules.Avatar.MuteList.MuteListModule),
            typeof(Halcyon.Region.CoreModules.Avatar.Profiles.AvatarProfilesModule),
            typeof(Halcyon.Region.CoreModules.Avatar.Search.AvatarSearchModule),
            typeof(Halcyon.Region.CoreModules.Avatar.Vegetation.VegetationModule),
            typeof(Halcyon.Region.CoreModules.CloudModule),
            typeof(Halcyon.Region.CoreModules.Scripting.DynamicTexture.DynamicTextureModule),
            typeof(Halcyon.Region.CoreModules.Scripting.EmailModules.EmailModule),
            typeof(Halcyon.Region.CoreModules.Scripting.EmailModules.GetEmailModule),
            typeof(Halcyon.Region.CoreModules.Scripting.HttpRequest.HttpRequestModule),
            typeof(Halcyon.Region.CoreModules.Scripting.LoadImageURL.LoadImageURLModule),
            typeof(Halcyon.Region.CoreModules.Scripting.RegionReady.RegionReady),
            typeof(Halcyon.Region.CoreModules.Scripting.VectorRender.VectorRenderModule),
            typeof(Halcyon.Region.CoreModules.Scripting.WorldComm.WorldCommModule),
            typeof(Halcyon.Region.CoreModules.Scripting.XMLRPC.XMLRPCModule),
            typeof(Halcyon.Region.CoreModules.ServiceConnectors.Interregion.LocalInterregionComms),
            typeof(Halcyon.Region.CoreModules.ServiceConnectors.Interregion.RESTInterregionComms),
            typeof(Halcyon.Region.CoreModules.SunModule),
            typeof(Halcyon.Region.CoreModules.WindModule),
            typeof(Halcyon.Region.CoreModules.World.Archiver.ArchiverModule),
            typeof(Halcyon.Region.CoreModules.World.Estate.EstateManagementModule),
            typeof(Halcyon.Region.CoreModules.World.Land.LandManagementModule),
            typeof(Halcyon.Region.CoreModules.World.Permissions.PermissionsModule),
            typeof(Halcyon.Region.CoreModules.World.Serializer.SerializerModule),
            typeof(Halcyon.Region.CoreModules.World.Sound.SoundModule),
            typeof(Halcyon.Region.CoreModules.World.WorldMap.MapSearchModule),
            typeof(Halcyon.Region.OptionalModules.Avatar.Concierge.ConciergeModule),
            typeof(Halcyon.Region.OptionalModules.Scripting.XmlRpcGridRouterModule.XmlRpcGridRouter),
            typeof(Halcyon.Region.OptionalModules.Scripting.XmlRpcRouterModule.XmlRpcRouter),
            typeof(Halcyon.Region.OptionalModules.World.TreePopulator.TreePopulatorModule),
            typeof(Halcyon.Region.CoreModules.Avatar.Profiles.OpenProfileModule),
        };
    }
}
