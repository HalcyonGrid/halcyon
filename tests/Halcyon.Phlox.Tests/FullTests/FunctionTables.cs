using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Types;
using LibreMetaverse;
using NUnit.Framework;

namespace CompilerTests.FullTests
{
    /// <summary>
    /// The LSL function tables are maintained by hand, in three places that must agree
    /// (docs/phlox/migration.md): Types/Defaults.cs (what the compiler knows, and each function's
    /// TableIndex, which compiled scripts store), Glue/SyscallShim.cs (the shim called for each
    /// TableIndex) and Glue/ISystemAPI.cs (what the host implements). Brief 22 removed the
    /// generator that had long stopped producing them; this is what guards them instead.
    /// </summary>
    [TestFixture]
    public class FunctionTables
    {
        private static readonly Dictionary<VarType, Type> ApiTypes = new Dictionary<VarType, Type>
        {
            [VarType.Integer] = typeof(int),
            [VarType.Float] = typeof(float),
            [VarType.String] = typeof(string),
            [VarType.Key] = typeof(string),
            [VarType.Vector] = typeof(Vector3),
            [VarType.Rotation] = typeof(Quaternion),
            [VarType.List] = typeof(LSLList),
            [VarType.Void] = typeof(void),
        };

        /// <summary>
        /// Long-running calls: the shim suspends the script and the host delivers the result
        /// later, so the host method returns nothing whatever the LSL function returns.
        /// </summary>
        private static readonly HashSet<string> Asynchronous = new HashSet<string>
        {
            "llRequestAgentData", "llRequestUsername", "llRequestDisplayName", "iwAvatarName2Key", "iwRezObject",
            "iwRezAtRoot", "llManageEstateAccess", "botCreateBot", "botGetBotOutfits", "botSearchBotOutfits",
            "iwDeliverInventory", "iwDeliverInventoryList",
        };

        /// <summary>
        /// Disagreements found when this test was written (brief 22, 2026-11-12) and left for a
        /// decision, since fixing them changes the LSL surface. Anything not listed fails.
        /// </summary>
        private static readonly HashSet<string> KnownDefects = new HashSet<string>
        {
            // The dictionary key is wrong; the compiler reads FunctionName, so scripts are unaffected.
            "key Shim_botRemoveBot names botRemoveBot",
            // llGetMassMKS (kilograms) runs llGetMass's shim (lindograms).
            "407 llGetMassMKS: Shim_llGetMass",
            // Known to the compiler but no shim: a script calling one indexes past the shim map.
            "528 llGetAnimationOverride: (no shim: the map has 528)",
            "529 llSetAnimationOverride: (no shim: the map has 528)",
            "530 llResetAnimationOverride: (no shim: the map has 528)",
        };

        private static void AssertOnlyKnown(List<string> problems) =>
            Assert.That(problems.Where(p => !KnownDefects.Contains(p)), Is.Empty);

        private static List<FunctionSig> ByIndex() =>
            Defaults.SystemMethods.Values.OrderBy(sig => sig.TableIndex).ToList();

        [Test]
        public void TableIndexesRunFromZeroWithoutGaps()
        {
            List<FunctionSig> functions = ByIndex();
            var problems = new List<string>();
            for (int i = 0; i < functions.Count; i++)
            {
                if (functions[i].TableIndex != i) problems.Add("position " + i + " has TableIndex " + functions[i].TableIndex + " (" + functions[i].FunctionName + ")");
            }
            foreach (KeyValuePair<string, FunctionSig> entry in Defaults.SystemMethods)
            {
                if (entry.Value.FunctionName != entry.Key) problems.Add("key " + entry.Key + " names " + entry.Value.FunctionName);
                if (entry.Value.ParamNames.Length != entry.Value.ParamTypes.Length) problems.Add(entry.Key + " has " + entry.Value.ParamTypes.Length + " types and " + entry.Value.ParamNames.Length + " names");
            }
            AssertOnlyKnown(problems);
        }

        [Test]
        public void EveryTableIndexCallsItsOwnShim()
        {
            var shimMap = (Delegate[])typeof(SyscallShim).GetField("_shimMap", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
            var problems = new List<string>();
            foreach (FunctionSig sig in ByIndex())
            {
                string expected = "Shim_" + sig.FunctionName;
                string actual = sig.TableIndex < shimMap.Length ? shimMap[sig.TableIndex].Method.Name : "(no shim: the map has " + shimMap.Length + ")";
                if (actual != expected) problems.Add(sig.TableIndex + " " + sig.FunctionName + ": " + actual);
            }
            if (shimMap.Length > Defaults.SystemMethods.Count) problems.Add("the map has " + shimMap.Length + " shims for " + Defaults.SystemMethods.Count + " functions");
            AssertOnlyKnown(problems);
        }

        [Test]
        public void EveryFunctionHasAnApiMethodOfTheSameSignature()
        {
            var problems = new List<string>();
            foreach (FunctionSig sig in ByIndex())
            {
                Type[] parameters = sig.ParamTypes.Select(type => ApiTypes[type]).ToArray();
                string described = sig.FunctionName + "(" + string.Join(", ", parameters.Select(p => p.Name)) + ")";
                MethodInfo method = typeof(ISystemAPI).GetMethod(sig.FunctionName, parameters);
                if (method == null) problems.Add(described + " is not in ISystemAPI");
                else if (method.ReturnType != (Asynchronous.Contains(sig.FunctionName) ? typeof(void) : ApiTypes[sig.ReturnType])) problems.Add(described + " returns " + method.ReturnType.Name + ", Defaults says " + sig.ReturnType);
            }
            AssertOnlyKnown(problems);
        }
    }
}
