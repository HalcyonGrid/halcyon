# 0023. Halcyon will build its own WebRTC voice, but not in this release

- Status: Accepted (direction decided; no work scheduled)
- Date: 2026-11-12
- Refines: 0022 (point 5, which left voice to the owner)

## Context

ADR 0022 left voice open. Vivox, which Halcyon's voice module uses, is ending for grids like this one. Second Life moved to WebRTC voice grid-wide on 2026-05-05, and Firestorm's OpenSim build uses WebRTC when a region announces it. The options considered were staying on Vivox, adopting the OpenSimulator WebRTC work built on the Janus server, or building Halcyon's own.

## Decision

1. **Halcyon will build its own WebRTC voice service and region module.** It will not adopt the OpenSimulator implementation. The viewer side is fixed by what Firestorm's OpenSim build and Cool VL Viewer expect (the `voice_server_type` announcement, `ProvisionVoiceAccountRequest`, `ParcelVoiceInfoRequest`, and `VoiceSignalingRequest`); a spike against a Janus container comes first when the work starts, and a brief is written then.
2. **Not in this release.** No brief is written, nothing is scheduled, and this release does not touch the voice module. The existing Vivox module stays as it is for now. It is not removed until its replacement exists.
3. **Until then, voice is at risk and documented as such.** `docs/viewer-support.md` says Vivox is ending and no replacement ships in this release; the release notes say the same.

## Consequences

- Grids that depend on voice have no supported future path until the work is done. The owner has accepted this.
- Nothing built in briefs 10 to 20 depends on voice, so the work can be added later without rework. The capability list canary (brief 14) will need one update when the new capabilities arrive.

## Evidence

- Owner's decision, 2026-11-12.
- `docs/viewer-support.md` (voice row); Firestorm `llvoiceclient.cpp` ("Keep Vivox only for OpenSim viewers"); Second Life's WebRTC rollout and the OpenSimulator Community Conference talk on WebRTC voice for OpenSimulator, as cited in 0022.
- Related: 0022.
