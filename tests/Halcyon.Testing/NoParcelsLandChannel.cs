using System.Collections.Generic;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Testing
{
    /// <summary>
    /// A land channel for a region with no parcels. The real land module needs a database;
    /// this lets scene code that looks parcels up (and finds none) run in a unit test.
    /// </summary>
    public class NoParcelsLandChannel : ILandChannel
    {
        public List<ILandObject> ParcelsNearPoint(Vector3 position) { return new List<ILandObject>(); }
        public List<ILandObject> AllParcels() { return new List<ILandObject>(); }
        public ILandObject GetLandObject(int x, int y) { return null; }
        public ILandObject GetLandObject(int localID) { return null; }
        public virtual ILandObject GetLandObject(float x, float y) { return null; }
        public ILandObject GetNearestLandObjectInRegion(float x, float y) { return null; }
        public bool IsLandPrimCountTainted() { return false; }
        public bool IsForcefulBansAllowed() { return false; }
        public virtual void UpdateLandObject(int localID, LandData data) { }
        public void UpdateLandPrimCounts() { }
        public void ReturnObjectsInParcel(int localID, uint returnType, UUID[] agentIDs, UUID[] taskIDs, IClientAPI remoteClient) { }
        public int ScriptedReturnObjectsInParcelByOwner(TaskInventoryItem scriptItem, UUID targetAgentID, LandData parcel, bool sameOwner) { return 0; }
        public int ScriptedReturnObjectsInParcelByIDs(SceneObjectPart callingPart, TaskInventoryItem scriptItem, List<UUID> targetIDs, int parcelLocalID) { return 0; }
        public void setParcelObjectMaxOverride(overrideParcelMaxPrimCountDelegate overrideDel) { }
        public void setSimulatorObjectMaxOverride(overrideSimulatorMaxPrimCountDelegate overrideDel) { }
        public void SetParcelOtherCleanTime(IClientAPI remoteClient, int localID, int otherCleanTime) { }
        public void RefreshParcelInfo(IClientAPI remoteClient, bool force) { }
        public virtual float GetBanHeight(bool isBanned) { return 0f; }
        public void RemoveAvatarFromParcel(UUID userID) { }
        public LandData ClaimPlusParcel(UUID parcelID, UUID userID) { return null; }
        public LandData AbandonPlusParcel(UUID parcelID) { return null; }
    }
}
