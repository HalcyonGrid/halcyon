using Halcyon.Configuration;
using LibreMetaverse;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Interfaces;
using Halcyon.Scripting.Shared;

namespace Halcyon.Testing
{
    public class MockScriptEngine : IScriptEngine
    {
        public MockScriptEngine(Scene world, IConfigSource configSource)
        {
            World = world;
            ConfigSource = configSource;
            Config = ConfigSource.Configs["Phlox"];
        }

        public IScriptWorkItem QueueEventHandler(object parms)
        {
            throw new System.NotImplementedException();
        }

        public Scene World { get; }

        public IScriptModule ScriptModule { get; }

        /// <summary>The events functions posted to a script, in order (a <c>linkset_data</c> event, for one).</summary>
        public System.Collections.Generic.List<(UUID ItemId, EventParams Event)> PostedScriptEvents { get; } = new System.Collections.Generic.List<(UUID, EventParams)>();

        public bool PostScriptEvent(UUID itemID, EventParams parms)
        {
            PostedScriptEvents.Add((itemID, parms));
            return true;
        }

        public bool PostReplyEvent(uint localID, UUID itemID, EventParams parms)
        {
            return PostObjectEvent(localID, parms);
        }

        /// <summary>The events functions posted to their object, in order (a <c>dataserver</c> answer, for one).</summary>
        public System.Collections.Generic.List<(uint LocalId, EventParams Event)> PostedObjectEvents { get; } = new System.Collections.Generic.List<(uint, EventParams)>();

        public bool PostObjectEvent(uint localID, EventParams parms)
        {
            PostedObjectEvents.Add((localID, parms));
            return true;
        }

        public DetectParams GetDetectParams(UUID item, int number)
        {
            throw new System.NotImplementedException();
        }

        /// <summary>The delays <c>llMinEventDelay</c> handed to the engine, in order, as the engine received them (after the function's own bounds).</summary>
        public System.Collections.Generic.List<(UUID ItemId, double Delay)> MinEventDelays { get; } = new System.Collections.Generic.List<(UUID, double)>();

        public void SetMinEventDelay(UUID itemID, double delay)
        {
            MinEventDelays.Add((itemID, delay));
        }

        public int GetStartParameter(UUID itemID)
        {
            throw new System.NotImplementedException();
        }

        public void SetScriptState(UUID itemID, bool state)
        {
            throw new System.NotImplementedException();
        }

        public bool GetScriptState(UUID itemID)
        {
            throw new System.NotImplementedException();
        }

        public void SetState(UUID itemID, string newState)
        {
            throw new System.NotImplementedException();
        }

        public void ApiResetScript(UUID itemID)
        {
            throw new System.NotImplementedException();
        }

        public void ResetScript(UUID itemID)
        {
            throw new System.NotImplementedException();
        }

        public IConfig Config { get; }

        public IConfigSource ConfigSource { get; }

        public string ScriptEngineName { get; }

        public IScriptApi GetApi(UUID itemID, string name)
        {
            throw new System.NotImplementedException();
        }

        public float GetTotalRuntime(UUID itemID)
        {
            throw new System.NotImplementedException();
        }

        public float GetAverageScriptTime(UUID itemID)
        {
            throw new System.NotImplementedException();
        }

        public int GetFreeMemory(UUID itemID)
        {
            throw new System.NotImplementedException();
        }

        public int GetUsedMemory(UUID itemID)
        {
            throw new System.NotImplementedException();
        }

        public int GetMaxMemory()
        {
            throw new System.NotImplementedException();
        }

        /// <summary>A script whose queue is empty: nothing makes llHTTPRequest sleep.</summary>
        public float GetEventQueueFreeSpacePercentage(UUID itemID)
        {
            return 1.0f;
        }

        public void SetTimerEvent(uint localID, UUID itemID, float sec)
        {
            throw new System.NotImplementedException();
        }

        /// <summary>What the functions that finish asynchronously handed back to their scripts, in order: item, value, delay.</summary>
        public System.Collections.Generic.List<(UUID Item, object Value, int Delay)> SysReturns { get; } = new System.Collections.Generic.List<(UUID, object, int)>();

        public void SysReturn(UUID itemId, object returnVal, int delay)
        {
            SysReturns.Add((itemId, returnVal, delay));
        }

        public void UpdateTouchData(uint localID, DetectParams[] det)
        {
            throw new System.NotImplementedException();
        }

        public void ChangeScriptEnabledLandStatus(SceneObjectGroup @group, bool enabled)
        {
            throw new System.NotImplementedException();
        }

        /// <summary>Whether the parcel lets the host's scripts run; true unless a test makes it false.</summary>
        public bool ScriptsCanRunOverride { get; set; } = true;

        public bool ScriptsCanRun(ILandObject parcel, SceneObjectPart hostPart)
        {
            return ScriptsCanRunOverride;
        }
    }
}