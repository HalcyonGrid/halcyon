using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Phlox.VM;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// Review of brief 64b, item 10: the loader uses a state it loaded (from disk, or from the object that crossed in) only when it fits the script. A state that does not is dropped and the script
    /// starts new, so that nothing in it can throw in the scheduler's loop (<see cref="RuntimeStateValidator"/> says what is checked and the Phlox tests hold it to every state the VM writes).
    /// </summary>
    [TestFixture]
    public class ScriptLoaderStateCheckTests
    {
        private static CompiledScript EmptyScript()
        {
            return new CompiledScript { ByteCode = new byte[16], ConstPool = new object[0], StateEvents = new[] { new EventInfo[0] }, NumGlobals = 0, AssetId = UUID.Random() };
        }

        [Test]
        public void AStateThatFitsTheScriptIsUsedAsItIs()
        {
            // Saved under the compiler the script runs on now (a state of another compiler-output version is dropped: PhloxCompilerStampTests).
            RuntimeState state = new RuntimeState(0) { CompilerOutputVersion = PhloxConstants.CompilerOutputVersion };

            Assert.That(ScriptLoader.AcceptState(EmptyScript(), state, UUID.Random()), Is.SameAs(state));
        }

        [Test]
        public void NoStateIsNoStateAndIsNotAnError()
        {
            Assert.That(ScriptLoader.AcceptState(EmptyScript(), null, UUID.Random()), Is.Null);
        }

        [Test]
        public void AStateThatDoesNotFitTheScriptIsDroppedSoTheScriptStartsNew()
        {
            RuntimeState outsideTheCode = new RuntimeState(0) { IP = 1_000_000 };
            RuntimeState notThisScriptsState = new RuntimeState(0) { LSLState = 5 };

            Assert.That(ScriptLoader.AcceptState(EmptyScript(), outsideTheCode, UUID.Random()), Is.Null);
            Assert.That(ScriptLoader.AcceptState(EmptyScript(), notThisScriptsState, UUID.Random()), Is.Null);
        }
    }
}
