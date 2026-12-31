// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The verdict lists of the parity guard (<see cref="LslNameParityGuardTests"/>): the Second Life names Halcyon does not implement. Each name is in exactly one list.
    /// A name that is neither implemented, nor in <see cref="Delayed"/>, nor deprecated in Second Life (Excluded: no work) fails the guard.
    /// </summary>
    internal static class LslParityVerdicts
    {
        /// <summary>
        /// <b>Delayed</b>: the only names allowed to stay missing for good. Each group says which missing subsystem or server feature it needs and what unblocks it.
        /// </summary>
        public static readonly ParityGroup[] Delayed =
        {
            new ParityGroup(
                "Experiences",
                "An experience service: experience keys, the experience key-value database, permission grants, and the experience-gated results of other functions.",
                "A Halcyon experience service (see \"What an experience service would need\" in docs/lsl-coverage.md); a subsystem of its own if experiences are wanted.",
                "llAgentInExperience llCreateKeyValue llDataSizeKeyValue llDeleteKeyValue llGetExperienceDetails llGetExperienceErrorMessage llKeyCountKeyValue " +
                "llKeysKeyValue llReadKeyValue llRequestExperiencePermissions llUpdateKeyValue",
                "ENV_NOT_EXPERIENCE ENV_NO_EXPERIENCE_LAND ENV_NO_EXPERIENCE_PERMISSION SIT_NOT_EXPERIENCE SIT_NO_EXPERIENCE_PERMISSION XP_ERROR_EXPERIENCES_DISABLED " +
                "XP_ERROR_EXPERIENCE_DISABLED XP_ERROR_EXPERIENCE_SUSPENDED XP_ERROR_INVALID_EXPERIENCE XP_ERROR_INVALID_PARAMETERS XP_ERROR_KEY_NOT_FOUND " +
                "XP_ERROR_MATURITY_EXCEEDED XP_ERROR_NONE XP_ERROR_NOT_FOUND XP_ERROR_NOT_PERMITTED XP_ERROR_NOT_PERMITTED_LAND XP_ERROR_NO_EXPERIENCE " +
                "XP_ERROR_QUOTA_EXCEEDED XP_ERROR_REQUEST_PERM_TIMEOUT XP_ERROR_RETRY_UPDATE XP_ERROR_STORAGE_EXCEPTION XP_ERROR_STORE_DISABLED XP_ERROR_THROTTLED " +
                "XP_ERROR_UNKNOWN_ERROR",
                "experience_permissions experience_permissions_denied"),
            new ParityGroup(
                "Agent environment",
                "llSetAgentEnvironment and llReplaceAgentEnvironment are experience functions: the script must run in an experience the avatar has granted, and the viewers take one avatar's environment only as an experience's push (GenericMessage PushExpEnvironment, keyed by the experience id).",
                "Delayed with experiences: built with the experience service, which supplies the consent and the experience id.",
                "llReplaceAgentEnvironment llSetAgentEnvironment",
                "ENV_INVALID_AGENT",
                ""),
            new ParityGroup(
                "Company experiences",
                "llOpenFloater works only for a script compiled in a Second Life-company experience.",
                "Delayed with experiences: needs the experience service and a viewer window the grid may open.",
                "llOpenFloater",
                "",
                ""),
            new ParityGroup(
                "Pathfinding",
                "A navigation mesh builder and a path follower (no navmesh, no character controller driven by paths).",
                "A navmesh builder for a region (and a pathfinding character in the physics engine); a subsystem of its own.",
                "llCreateCharacter llDeleteCharacter llEvade llExecCharacterCmd llFleeFrom llGetClosestNavPoint llGetStaticPath llNavigateTo llPatrolPoints llPursue " +
                "llUpdateCharacter llWanderWithin",
                "AVOID_CHARACTERS AVOID_DYNAMIC_OBSTACLES AVOID_NONE CHARACTER_ACCOUNT_FOR_SKIPPED_FRAMES CHARACTER_AVOIDANCE_MODE CHARACTER_CMD_JUMP " +
                "CHARACTER_CMD_SMOOTH_STOP CHARACTER_CMD_STOP CHARACTER_DESIRED_SPEED CHARACTER_DESIRED_TURN_SPEED CHARACTER_LENGTH CHARACTER_MAX_ACCEL " +
                "CHARACTER_MAX_DECEL CHARACTER_MAX_SPEED CHARACTER_MAX_TURN_RADIUS CHARACTER_ORIENTATION CHARACTER_RADIUS CHARACTER_STAY_WITHIN_PARCEL CHARACTER_TYPE " +
                "CHARACTER_TYPE_A CHARACTER_TYPE_B CHARACTER_TYPE_C CHARACTER_TYPE_D CHARACTER_TYPE_NONE FORCE_DIRECT_PATH GCNP_RADIUS GCNP_STATIC HORIZONTAL " +
                "PATROL_PAUSE_AT_WAYPOINTS PURSUIT_FUZZ_FACTOR PURSUIT_GOAL_TOLERANCE PURSUIT_INTERCEPT PURSUIT_OFFSET PU_EVADE_HIDDEN PU_EVADE_SPOTTED " +
                "PU_FAILURE_DYNAMIC_PATHFINDING_DISABLED PU_FAILURE_INVALID_GOAL PU_FAILURE_INVALID_START PU_FAILURE_NO_NAVMESH PU_FAILURE_NO_VALID_DESTINATION " +
                "PU_FAILURE_OTHER PU_FAILURE_PARCEL_UNREACHABLE PU_FAILURE_TARGET_GONE PU_FAILURE_UNREACHABLE PU_GOAL_REACHED PU_SLOWDOWN_DISTANCE_REACHED " +
                "REQUIRE_LINE_OF_SIGHT TRAVERSAL_TYPE TRAVERSAL_TYPE_FAST TRAVERSAL_TYPE_NONE TRAVERSAL_TYPE_SLOW VERTICAL WANDER_PAUSE_AT_WAYPOINTS",
                "path_update"),
            new ParityGroup(
                "Attachment slots",
                "OBJECT_ATTACHED_SLOTS_AVAILABLE counts the attachment slots an avatar has left, and Halcyon has no limit on the attachments an avatar wears (only the 255 a child agent update carries): any answer would be made up.",
                "A rule of the grid for how many attachments an avatar may wear, enforced when one is attached; then the constant is the limit minus the count.",
                "",
                "OBJECT_ATTACHED_SLOTS_AVAILABLE",
                ""),
            new ParityGroup(
                "Floating by attachment",
                "AGENT_FLOATING_VIA_SCRIPTED_ATTACHMENT is set while a scripted attachment holds the avatar above the ground; the wiki does not say what lifts them, and Halcyon has no avatar float by attachment to report.",
                "A defined float-by-attachment rule for avatars, and the wiki's statement of when the bit is set.",
                "",
                "AGENT_FLOATING_VIA_SCRIPTED_ATTACHMENT",
                ""),
            new ParityGroup(
                "Parcel entry for objects",
                "STATUS_DIE_AT_NO_ENTRY deletes a physical object that tries to enter a parcel that does not admit it; an object's move is not checked against parcel entry (an avatar's is), so there is nothing for the status to switch. REZ_FLAG_DIE_ON_NOENTRY waits for the same thing.",
                "Parcel entry checked for an object's move (a physical one's step and a script's llSetPos alike), and the delete rule.",
                "",
                "STATUS_DIE_AT_NO_ENTRY",
                ""),
            new ParityGroup(
                "Touch pass-on states",
                "PASS_ALWAYS, PASS_IF_NOT_HANDLED and PASS_NEVER are the values of llPassTouches and llPassCollisions; Halcyon stores a boolean (a column of the prims table, a whole-row writer, and an XML element and a Thoosa member), so PASS_NEVER needs a third stored state.",
                "A stored tri-state for a prim in a table of its own keyed by the prim id (rolling-upgrade rules, ADR 0047), with a Thoosa member and an XML element, and the touch and collision dispatch reading it; or 11.0 where the existing column may change.",
                "",
                "PASS_ALWAYS PASS_IF_NOT_HANDLED PASS_NEVER",
                ""),
            new ParityGroup(
                "Parcel media loop duration",
                "PARCEL_MEDIA_COMMAND_LOOP_SET gets or sets a parcel's media loop duration; the wiki says it may not be functional, no viewer behaviour for the command is documented, and its only honest home is a stored value of its own (a table keyed by parcel, with a region upgrade) that nothing would act on.",
                "Evidence that a viewer acts on the command (or a script need that the query alone would serve); then a table of its own keyed by parcel id (ADR 0047), sent to the viewers in the media command and answered by llParcelMediaQuery.",
                "",
                "PARCEL_MEDIA_COMMAND_LOOP_SET",
                ""),
            new ParityGroup(
                "Region fly-over block",
                "REGION_FLAG_BLOCK_FLYOVER is the bit llGetRegionFlags reports when the region blocks flying over parcels that deny entry; Halcyon has no region or estate setting that blocks fly-over, so the bit would never be set and the constant would promise a rule that does not exist.",
                "A region or estate rule that blocks flying over a parcel (with its enforcement in the avatar's movement); then llGetRegionFlags reports it and the constant is added.",
                "",
                "REGION_FLAG_BLOCK_FLYOVER",
                ""),
            new ParityGroup(
                "Mail to an owner",
                "llTargetedEmail sends a mail to the address of the object's owner. The grid has no mail service by design: llEmail does nothing unless an operator turns on an SMTP relay (off by default), and the instant-message bridge, not mail, is the way to reach a resident outside the world. A function that took the call and sent nothing would drop mail without a word, and one that mailed through an operator's relay would send to an address no script may see on the strength of a rule the wiki leaves open (it does not say whether the address must be verified).",
                "A grid mail service that mails only addresses their owners confirmed (or the instant-message bridge taking a script's message for its owner), with the wiki's limits: 20 seconds' delay, 500 messages an hour per owner, 4096 bytes in all; then llTargetedEmail and its two constants are added.",
                "llTargetedEmail",
                "TARGETED_EMAIL_OBJECT_OWNER TARGETED_EMAIL_ROOT_CREATOR",
                ""),
            new ParityGroup(
                "HDR sky settings",
                "SKY_SUN_BRIGHTNESS, SKY_AMBIENT_SKY_SATURATION, SKY_HDR_OFFSET, SKY_HDR_MAX, SKY_HDR_MIN, SKY_HDR_TONEMAPPER, SKY_HDR_TONEMAPPER_AMOUNT, SKY_VERSION and SKY_COLORGRADE_LUT are rules of llSetEnvironment and llGetEnvironment for the sky's HDR exposure, tonemapper and colour-grading fields, and SKY_TONEMAPPER_PBR_NEUTRAL, SKY_TONEMAPPER_ACES and SKY_TONEMAPPER_LUT are the values of the tonemapper field; Halcyon's sky settings have none of these fields, so a set would be dropped and a get would answer a made-up number.",
                "The HDR exposure, tonemapper and colour-grading fields in the sky settings (stored, sent to the viewers in the environment and read and set by the two functions), and a viewer that renders them.",
                "",
                "SKY_AMBIENT_SKY_SATURATION SKY_COLORGRADE_LUT SKY_HDR_MAX SKY_HDR_MIN SKY_HDR_OFFSET SKY_HDR_TONEMAPPER SKY_HDR_TONEMAPPER_AMOUNT SKY_SUN_BRIGHTNESS SKY_TONEMAPPER_ACES SKY_TONEMAPPER_LUT SKY_TONEMAPPER_PBR_NEUTRAL SKY_VERSION",
                ""),
            new ParityGroup(
                "Die without the rezzer",
                "Second Life's rule for when a rezzer counts as gone. REZ_FLAG_DIE_ON_NO_REZZER is a rez flag of llRezObjectWithParams and STATUS_DIE_ON_NO_REZZER an llSetStatus flag (off by default); both delete the object when its rezzer is gone. The wiki (STATUS_DIE_ON_NO_REZZER, revision 1219242) says the object is deleted when the object whose script rezzed it leaves the region (delete, take, return, detach, logout, a border crossing), and leaves open how soon, whether an avatar teleporting away from its worn rezzer counts, whether the rezzer is the whole linkset or the script's prim, where a no-copy child lands and what a region restart does.",
                "The result of the Second Life check request 138-die-on-no-rezzer.",
                "",
                "REZ_FLAG_DIE_ON_NO_REZZER STATUS_DIE_ON_NO_REZZER",
                ""),
        };
    }
}
