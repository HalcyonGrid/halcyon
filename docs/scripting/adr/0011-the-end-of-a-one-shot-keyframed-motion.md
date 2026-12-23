# 0011. The end of a one-shot keyframed motion: a stopped motion, stored as such

- Status: Accepted
- Date: 2026-12-23
- Decided by: the worker, with the owner's rules for the fix (a restart neither replays a finished one-shot motion nor logs an error, a motion cut off part way behaves as before, loops carry on, stored content loads safely)
- Read with: [ADR thoosa/0001](../../thoosa/adr/0001-thoosa-protobuf-region-serialization.md) (the stored animation), [lsl-coverage.md](../../lsl-coverage.md)

## Context

`llSetKeyframedMotion` plays a list of keyframes on a linkset's root prim in one of four modes: `KFM_FORWARD` and `KFM_REVERSE` run the list once, `KFM_LOOP` and `KFM_PING_PONG` never end. The motion is a property of the prim, kept in the region database and the object XML (**Documented**: the Second Life wiki's page for `llSetKeyframedMotion`, read 2026-12-23): "A Keyframed motion is a prim property in some respect", "It will survive take and copy", "It will survive server restart", and "When a KFM_LOOP or KFM_PING_PONG is initiated the motion is preserved after the script is removed". The `KFM_COMMAND` option says: "STOP will pause the animation AND reset it to the beginning", "PAUSE will pause the animation without resetting" and "PLAY will resume a paused or stopped animation". **The page does not say what a one-shot motion is when it reaches its last keyframe**, nor whether `KFM_CMD_PLAY` plays it again; it says only to use `moving_end` to learn that it ended and `llSetPos` to confirm the place.

What the region did when a one-shot motion ended: it stopped moving the prim and left the stored animation as playing, with its position one past the last keyframe (`-1` for a reverse motion). A region that loaded that row reset the position to 0 "since it wrapped anyway" and played the whole motion again from where the prim now stood, which left it displaced and logged an error. A reverse motion's `-1` was not caught by the check at all: it threw an index error on its first frame. The same error came from a rotation or position list that was empty (the object XML of a take and rez gives a translation-only motion an empty rotation list, where `llSetKeyframedMotion` makes none) or shorter than the list of times.

## Decision

1. **A one-shot motion that has run to its last keyframe is a stopped motion**, as `KFM_CMD_STOP` leaves one: its command is `Stop`, its position is back at its first keyframe (the last, for `KFM_REVERSE`) and no time has run on it. It is what the region stores, so a load does not start it. The wiki is silent on the end, and "reset to the beginning" is its word for a stopped motion.
2. **`KFM_CMD_PLAY` on a stopped motion plays it again from where the prim stands**, which is what the region did with an ended one-shot motion before (it reset the position and ran it again). `KFM_CMD_STOP` on a reverse motion returns it to its last keyframe, its beginning.
3. **A position outside the keyframes is repaired in one place**, `KeyframeAnimation.RepairPosition`, at a load, at a restore and at a frame. A one-shot motion with such a position is the signature of the old storage (or of corrupt content) and is stopped where the prim stands; a loop or a ping-pong is put on the nearest keyframe and runs on. Nothing is logged above debug level: it is not an operator's problem.
4. **A keyframe with no entry in a list moves nothing.** An empty list is the same as no list, and a list shorter than the times is read as having no entry for the keyframes it lacks.
5. **A frame works on one animation**, so that a script that sets a new motion while a frame runs cannot make the frame read two animations.
6. **No stored format changes.** The stored animation keeps its fields; what changes is the value a finished motion is stored with.

## Consequences

- A region that restarts leaves every finished one-shot motion where it is, and runs loops and ping-pongs on. A motion cut off part way runs on to its end from where it was in its keyframe: the region that loads it starts the motion's clock again, so the time it was down is not run on the motion.
- Rows that earlier regions wrote with a finished motion still playing are repaired when they load, with no migration.
- A region of 10.0.x that loads a row of this release finds a stopped motion and leaves it alone.
