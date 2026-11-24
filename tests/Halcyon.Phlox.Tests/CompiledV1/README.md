# Programs and saved states of compiler-output version 1

A script's saved state is a position in the code the compiler emitted, and the engine keeps running a saved state on the compiled program it was saved on
(ADR 0047, amendment 2026-11-24). These fixtures are what version 1 (everything a 0.9.x install and the 10.0 development builds up to `list.key` wrote) looked like,
made by the version-1 compiler and the version-1 VM, so that no later build can claim to run it without proving it.

| Folder | What |
| --- | --- |
| `lsl/` | The 40 programs: 30 copied from the golden corpus (`programs`, `repo`, `unit`, `grammar`; the file name is the corpus folder and name) and 10 written for this, because the corpus has nothing that sleeps in a loop, listens, scans or calls through several frames. |
| `programs/` | `<name>.plx`: the program as the version-1 compiler compiled it (the protobuf of `SerializedScript`, the same file a compile cache holds); `<name>.golden`: the record of its run on the version-1 VM. |
| `states/` | `<name>.at<N>.state`: a saved state (the protobuf of `SerializedRuntimeState`, stamped version 1) captured after `N` scheduling units of the run; `<name>.at<N>.resume`: what the version-1 build did from there, to the end. |
| `opcodes-v1.txt` | The instruction set of the version-1 compiler, name and number. The instruction set only grows; a test fails when one of these is removed or renumbered. |

## The record of a run

`tests/Halcyon.Phlox.Tests/Harness/ScriptRunHarness.cs` (`ScriptRun`) drives a program on the VM with a stand-in host and writes down what happened, one line each: the events delivered, every `ll` and `iw`
call with its arguments, state changes, sleeps woken, and last the final state of the script (its LSL state, timer, listens and every global). The host answers the list and string functions and the detected-event
functions from a small table and every other call with the default of its type; the events (`timer`, `touch_start`, `link_message`, `listen`, `sensor`, `no_sensor`, `on_rez`, `changed`, `dataserver`,
`attach`, `run_time_permissions`, `collision_start`, `touch_end`) are delivered in a fixed order, twice over, to each state that has a handler; a script that loops on `llSleep` is stopped after six sleeps. Nothing
depends on the clock. A key and a string are the same value on the VM, so the record cannot tell them apart: the key marks that version 2 added to lists are not in it.

## How they were made

1. A scratch checkout of the commit before the compiler-output version became 2 (`3005215e`, the merge of the LSL alignment bundle A, whose parent chain has `CompilerOutputVersion = 1` in
   `src/Halcyon.Scripting/PhloxConstants.cs`), outside the repository.
2. `ScriptRunHarness.cs` copied into that checkout's `tests/Halcyon.Phlox.Tests`, with a small test that, for each program of `lsl/`, compiled it with `CompilerFrontend`, gave it an asset id derived from its name, wrote the
   `SerializedScript` as `<name>.plx`, ran it with `ScriptRun.Start(...).RunAll()` and wrote the log as `<name>.golden`; and for the `states/` entries ran `N` calls of `ScriptRun.Advance()`, wrote
   `SerializedRuntimeState.FromRuntimeState(state, 1)` as `<name>.at<N>.state`, and the rest of the run as `<name>.at<N>.resume` (its first line says the battery position and the sleeps woken to resume from).
3. The files were copied here. The checkout was deleted.

Do not regenerate them with a newer build: the point is that they are old.
