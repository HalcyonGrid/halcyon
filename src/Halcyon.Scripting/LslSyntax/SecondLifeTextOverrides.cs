// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;

namespace Halcyon.Scripting.LslSyntax
{
    /// <summary>
    /// Halcyon's own words for the names whose Second Life tooltip (<see cref="SecondLifeLslText"/>, generated) says something untrue of Halcyon. One line per name, with the reason in a comment.
    /// Only a name Second Life defines and the editor shows is here, and only where the generated text is wrong for Halcyon: text that is merely worded differently is left as it is.
    /// The generated file is never edited by hand; a name here replaces its tooltip, and nothing else about its entry.
    /// </summary>
    internal static class SecondLifeTextOverrides
    {
        public static readonly IReadOnlyDictionary<string, string> Functions = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // Phlox counts a script's memory itself and gives every script the same 131072 bytes; Second Life's text speaks of Mono and LSO.
            ["llGetUsedMemory"] = "Returns an integer representing the number of bytes of memory the script is using, as Phlox, Halcyon's script VM, counts it. A script has 131072 bytes (128 KiB).",
            // The limit is fixed: 131072 is accepted (TRUE), any other value is FALSE and changes nothing.
            ["llSetMemoryLimit"] = "Every script has 131072 bytes (128 KiB) and the limit cannot be changed. Returns TRUE if limit is 131072 and FALSE for any other value.",
            // Only PROFILE_SCRIPT_MEMORY starts the recording, any other value stops it; llGetSPMaxMemory reads the peak; no Mono, and no cost to performance is claimed.
            ["llScriptProfiler"] = "Starts recording the script's peak memory use when flags is PROFILE_SCRIPT_MEMORY and stops recording for any other value (PROFILE_NONE); llGetSPMaxMemory reads the peak. The memory is counted by Phlox, Halcyon's script VM.",
            // The call has a delay in Halcyon, so "without a script delay" is untrue; the length is left out so that the text does not go stale with the delay.
            ["llSetLinkMedia"] = "Sets the media parameters specified by params on face of the linked prim link. Returns an integer STATUS_* flag detailing success or failure.",
            // Halcyon pays the object owner's account in the grid's currency, says so on the debug channel without the permission, and returns 1 for a payment made.
            ["llGiveMoney"] = "Transfers the specified amount of the grid's currency from the object's owner to the destination avatar. Needs PERMISSION_DEBIT granted by the owner; without it nothing is paid and the debug channel says so. Returns 1 if the payment was made and 0 if it was not (use llTransferLindenDollars to match a payment to its transaction_result event).",
            // The grid's currency, from the object's owner.
            ["llTransferLindenDollars"] = "Transfers amount of the grid's currency from the object's owner to the destination avatar, requiring the PERMISSION_DEBIT permission. Returns a key that matches the transaction_result event the transfer ends with.",
            // llGetWallclock answers the time of day on the region host's clock, not Pacific time.
            ["llGetWallclock"] = "Returns a float representing the time in seconds since midnight on the clock of the machine the region runs on, in its local time zone.",
            // The answer is the region's external host name setting, not a Linden Lab server name.
            ["llGetSimulatorHostname"] = "Returns a string containing the external host name of the region running the script, as the region is configured.",
            // The object's mail goes out through the SMTP relay the region's operator turns on (off by default), from the object's key at the domain the operator sets (EmailModule).
            ["llEmail"] = "Sends an email with the given destination address, subject, and body msg. It is sent only when the region's operator has turned on outgoing mail, from the object's key at the mail domain the operator sets. See llGetNextEmail for mail to an object.",
            // Mail reaches an object only through the inbound mail store the region's operator sets up (GetEmailModule); the address is the object's key at the operator's mail domain.
            ["llGetNextEmail"] = "Requests the next queued email via the email event. An email reaches the object only when the region's operator has set up incoming mail; it must be sent to the object's key at the operator's mail domain, from the given sender address (or any address if blank), with the given subject (or any subject if blank).",
            // The value is the region host's local time of day taken modulo four hours (LSLSystemAPI.llGetTimeOfDay), not the parcel's or region's environment.
            ["llGetTimeOfDay"] = "Returns a float with subsecond precision: the time of day on the clock of the machine the region runs on, in its local time zone, in seconds modulo four hours (0 to 14400).",
            // One floor for every event; the lifecycle events always pass; the newest game_control is held, not dropped; a value is held to 0 to 60 seconds (MinEventDelay).
            ["llMinEventDelay"] = "Sets the shortest time between the events the script is given, 0 to 60 seconds (more is held to 60, 0 removes the delay). An event that arrives sooner is dropped, except state_entry, state_exit and on_rez, which always pass, and game_control, whose newest state is held and given when the delay ends.",
            // No experience: the avatar's own HAL_PERMISSION_FORCE_SIT stands in for it (ADR scripting/0008).
            ["llSitOnLink"] = "Forces the avatar specified by agent_id (who must have granted the script HAL_PERMISSION_FORCE_SIT) to sit on the sit target of the prim indicated by link. If occupied, searches down the linkset for an available sit target. Returns an integer: SIT_OK, or a SIT_* or HAL_SIT_NO_PERMISSION code on failure.",
            // Chat is heard within the region's own say, shout and whisper distances (the [Chat] settings); llGetEnv has no chat_range, shout_range or whisper_range key.
            ["llSay"] = "Broadcasts the message msg to all scripts or agents listening on channel within the region's say distance, a setting of the region. Agents listen on PUBLIC_CHANNEL (0) and DEBUG_CHANNEL (2147483647). All other channels are for script-to-script communication.",
            ["llShout"] = "Broadcasts the message msg to all scripts or agents listening on channel within the region's shout distance, a setting of the region. Agents listen on PUBLIC_CHANNEL (0) and DEBUG_CHANNEL (2147483647). All other channels are for script-to-script communication.",
            ["llWhisper"] = "Broadcasts the message msg to all scripts or agents listening on channel within the region's whisper distance, a setting of the region. Agents listen on PUBLIC_CHANNEL (0) and DEBUG_CHANNEL (2147483647). All other channels are for script-to-script communication.",
            // The value is the UTC time of day with subsecond precision (LSLSystemAPI.llGetGMTclock), not cut to whole seconds.
            ["llGetGMTclock"] = "Returns a float representing the time in seconds since midnight GMT, with subsecond precision.",
            // The count is the region's: one pool of URLs for every object, attached or not (UrlModule.GetFreeUrls).
            ["llGetFreeURLs"] = "Returns an integer representing the number of HTTP URLs the region still has available.",
            // A secure URL is granted only when the region's public address is https (a proxy in front terminates TLS); there is no port of its own (UrlModule.RequestSecureURL).
            ["llRequestSecureURL"] = "Asynchronously requests one secure HTTPS URL for use by this object, triggering an http_request event. The request is denied unless the region's operator has set an https public address. Returns a key query handle.",
            // Energy is not tracked: llGetEnergy always answers 1.0.
            ["llGetEnergy"] = "Returns a float representing the energy of the object as a fraction (0.0 to 1.0) of its maximum capacity; it is always 1.0.",
            // llGetMass answers kilograms, the same number as llGetMassMKS (LSLSystemAPI.Kilograms2Lindograms).
            ["llGetMass"] = "Returns a float representing the mass of the object in kilograms. Returns the total linkset mass if called from the root, or the individual prim's mass if called from a child prim. Returns the wearer's mass if inside an attachment.",
            ["llGetMassMKS"] = "Returns a float representing the mass of the object in kilograms, the same number as llGetMass.",
            // Only nine statistics are measured; every other one, and a number that is no statistic, gives 0.0 (LSLSystemAPI.llGetSimStats).
            ["llGetSimStats"] = "Returns a float containing the value of the requested region statistic specified by stat_type. SIM_STAT_AGENT_COUNT, SIM_STAT_CHILD_AGENT_COUNT, SIM_STAT_ACTIVE_SCRIPT_COUNT, SIM_STAT_UNACKED_BYTES, SIM_STAT_PACKETS_IN, SIM_STAT_PACKETS_OUT, SIM_STAT_FRAME_MS, SIM_STAT_OTHER_MS and SIM_STAT_SCRIPT_MS are measured; any other statistic gives 0.0.",
            // Only a current username is found: no name history is kept.
            ["llRequestUserKey"] = "Asynchronously requests the Agent ID key (UUID) for the agent specified by their current username, returning NULL_KEY if not found. A former username is not found. Returns a key query handle for the dataserver event.",
            // A value is held to 0.0 to 1.0 (SetAlpha), with no minimum of 0.1.
            ["llSetAlpha"] = "Sets the diffuse texture alpha (opacity) of face. If face is ALL_SIDES, applies to all faces. Values are clamped between 0.0 and 1.0 (where 1.0 is fully opaque).",
            // A list of separators or spacers has no limit of eight entries (LSLSystemAPI.llParseString2List, llParseStringKeepNulls).
            ["llParseString2List"] = "Breaks the string src into a list of substrings, discarding any separators, keeping spacers, and omitting any empty null values.",
            ["llParseStringKeepNulls"] = "Breaks the string src into a list of substrings, discarding separators and keeping spacers, while preserving empty null values (unlike llParseString2List).",
            // Every owner on the parcel is listed, in no set order, with no cap of 100 and no permission check (LandObject.getLandObjectOwners).
            ["llGetParcelPrimOwners"] = "Returns a list of strides (formatted as [key owner, integer land_impact]) representing owners of objects on the parcel at pos.",
            // The music URL is read for any script, whoever owns the land (LSLSystemAPI.llGetParcelMusicURL).
            ["llGetParcelMusicURL"] = "Returns a string containing the parcel's streaming music (audio) URL.",
            // A scale never fails for a keyframed motion or the parcel's capacity: only a physical linkset or a size outside the limits refuses it (LSLSystemAPI.TryGetScaleFactorRange).
            ["llScaleByFactor"] = "Attempts to uniformly resize the entire object by scaling_factor, maintaining size-position ratios of the prims. Fails if the linkset is physical or would exceed prim scale limits.",
            ["llGetMaxScaleFactor"] = "Returns a float representing the maximum scale factor that can be applied to the object via llScaleByFactor without violating size limits.",
            // The deprecated particle functions make no particles (LSLSystemAPI.llMakeExplosion and the three after it).
            ["llMakeExplosion"] = "Deprecated. Makes no particles. Use llParticleSystem instead.",
            ["llMakeFire"] = "Deprecated. Makes no particles. Use llParticleSystem instead.",
            ["llMakeFountain"] = "Deprecated. Makes no particles. Use llParticleSystem instead.",
            ["llMakeSmoke"] = "Deprecated. Makes no particles. Use llParticleSystem instead.",
            // These deprecated functions do nothing (LSLSystemAPI.llSound, llSoundPreload, llCollisionSprite, llSetPrimURL) or answer an empty string (llXorBase64Strings).
            ["llSound"] = "Deprecated (use llPlaySound instead). Plays no sound.",
            ["llSoundPreload"] = "Deprecated (use llPreloadSound instead). Does nothing.",
            ["llCollisionSprite"] = "Deprecated. Does nothing.",
            ["llSetPrimURL"] = "Deprecated (use llSetPrimMediaParams instead). Does nothing.",
            ["llXorBase64Strings"] = "Deprecated (use llXorBase64 instead). Always returns an empty string.",
            // llXorBase64StringsCorrect works on the decoded bytes, so a null byte is no exception (LSLSystemAPI.llXorBase64StringsCorrect).
            ["llXorBase64StringsCorrect"] = "Deprecated (use llXorBase64 instead). Correctly performs a bitwise exclusive OR (XOR) on Base64 strings str1 and str2.",
        };

        public static readonly IReadOnlyDictionary<string, string> Constants = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // Halcyon sets it for one of its own bots (an avatar the region runs for a script), not for an agent registered anywhere.
            ["AGENT_AUTOMATED"] = "Used with llGetAgentInfo to identify if the avatar is one of Halcyon's own bots (an avatar the region runs for a script).",
            // The account-creation date is the UTC date.
            ["DATA_BORN"] = "Used with llRequestAgentData to return the agent's account creation ('born on') date as a string in ISO 8601 format (YYYY-MM-DD), in UTC.",
            // No experiences in Halcyon: a HUD is never listed whatever the flag.
            ["FILTER_FLAG_HUDS"] = "Filter flag used with llGetAttachedListFiltered. It has no effect: it only matters for a script run with an experience, Halcyon has no experiences, and HUDs are never listed.",
            // One limit for every script: 16384 bytes at most, 2048 by default, a value outside 1 to 16384 is ignored.
            ["HTTP_BODY_MAXLENGTH"] = "Sets the maximum (UTF-8 encoded) byte length of the HTTP response body, from 1 to 16384 bytes (the default is 2048). A value outside that range is ignored.",
            // Land passes are sold for the grid's currency.
            ["PARCEL_FLAG_USE_LAND_PASS_LIST"] = "Flag used with llGetParcelFlags to check if the parcel restricts access via purchasable land passes (sold for the grid's currency).",
            // Halcyon's physics engine, not Second Life's.
            ["PRIM_PHYSICS"] = "Prim parameter [PRIM_PHYSICS, integer boolean] to get or set whether the object responds to the region's physics.",
            // The flag holds for an avatar seated by llSitOnLink; no experience (ADR scripting/0008 point 5).
            ["PRIM_ALLOW_UNSIT"] = "Prim parameter for allowing or restricting manual standing for avatars seated on this prim by llSitOnLink. Ignored if the avatar was not seated via llSitOnLink. When restriction is active, such an avatar cannot stand or select another prim to sit on from its viewer; a teleport, llUnSit or another llSitOnLink still moves it.",
            // A manual sit goes to another sit target of the object, or is refused when there is none (ADR scripting/0008 point 5); no experience.
            ["PRIM_SCRIPTED_SIT_ONLY"] = "Prim parameter restricting manual sitting on this prim. When active, its sit target can only be used through llSitOnLink: a sit the avatar asks for is seated on another sit target of the object, or refused when there is none.",
            // Phlox allots every script the same 131072 bytes; the figure is read when asked.
            ["OBJECT_SCRIPT_MEMORY"] = "Flag used with llGetObjectDetails to get the script memory in bytes allotted to the scripts of the object or agent: 131072 for each script.",
            // Halcyon's NULL_KEY is a key constant, not a string (Phlox's DefaultConstants).
            ["NULL_KEY"] = "A special key constant used as a null or empty key value.",
            // An object with STATUS_DIE_AT_EDGE starts out unset, and the region deletes it before it would be returned (SceneObjectPart.DIE_AT_EDGE, Scene.CheckDieAtEdge before Scene.CheckReturnAtEdge).
            ["STATUS_DIE_AT_EDGE"] = "Status flag (default FALSE) that causes the object to be deleted (and not returned) if it goes off-world (useful for bullets or rockets). It overrides STATUS_RETURN_AT_EDGE.",
            ["STATUS_RETURN_AT_EDGE"] = "Status flag causing the object to be returned to its owner when it goes off-world, unless STATUS_DIE_AT_EDGE is also set: the object is then deleted.",
            // The sandbox is a sphere of SceneObjectGroup.SandboxRadius around where the object stood when the flag was set, inside the region.
            ["STATUS_SANDBOX"] = "Status flag (default FALSE) that keeps the object within its region and within 10 meters of where it was when the flag was set.",
            // A prim's material also sets its density, and so its mass (Material.cs, ADR physics/0007).
            ["PRIM_MATERIAL"] = "Prim parameter [PRIM_MATERIAL, integer PRIM_MATERIAL_*] to get or set the prim's material. The material determines the default collision sound, sprite, friction coefficient, restitution coefficient (elasticity) and density, and so the mass.",
            // A density outside Material.MIN_DENSITY to Material.MAX_DENSITY is refused whole and nothing changes (llSetPhysicsMaterial).
            ["DENSITY"] = "Used with llSetPhysicsMaterial to indicate that the density parameter is enabled (which overrides the previous value). Must be between 0.1 and 22587 kg/m³; a value outside that range is refused and nothing changes.",
            // The physics layer holds a vehicle's parameters to its own ranges (VehicleDynamics.ClampFloatParam, ClampVectorParam and VehicleLimits).
            ["VEHICLE_BUOYANCY"] = "Vehicle float parameter (range -2 to 30) defining buoyancy, where -1.0 represents double gravity and 1.0 represents full anti-gravity.",
            ["VEHICLE_LINEAR_FRICTION_TIMESCALE"] = "Vehicle vector parameter specifying the timescales (range [0.0156, 1000] seconds per axis) for the exponential decay of linear velocity along the vehicle's preferred axes (at, left, up).",
            ["VEHICLE_ANGULAR_FRICTION_TIMESCALE"] = "Vehicle vector parameter specifying the timescales (range [0.0156, 1000] seconds per axis) for the exponential decay of angular velocity about the vehicle's preferred axes (at, left, up).",
            ["VEHICLE_LINEAR_MOTOR_DIRECTION"] = "Vehicle vector parameter specifying the direction and magnitude of the linear velocity (each axis held to -200 to 200 m/s) that the vehicle's linear motor attempts to achieve.",
            // Only llPushObject is checked against the flag (LSLSystemAPI.PushBlockedByVehicle).
            ["VEHICLE_FLAG_BLOCK_INTERFERENCE"] = "Vehicle flag that prevents attachments worn by passengers from pushing the vehicle via llPushObject.",
            // The answer is '0,0,0,0,0,0' with no spaces (LSLSystemAPI.GetAgentData).
            ["DATA_RATING"] = "Deprecated. Used with llRequestAgentData to return the string '0,0,0,0,0,0'. It formerly returned a comma-separated list of positive and negative ratings (behavior, appearance, and building) before ratings were removed.",
            // Halcyon keeps no payment information: the DATA_PAYINFO answer is always '0' (LSLSystemAPI.GetAgentData).
            ["DATA_PAYINFO"] = "Used with llRequestAgentData to return a string containing the integer mask for payment status. Halcyon keeps no payment information, so the answer is always '0'.",
            ["PAYMENT_INFO_ON_FILE"] = "Flag of the DATA_PAYINFO answer of llRequestAgentData for payment information on file. Halcyon keeps no payment information, so it is never set.",
            ["PAYMENT_INFO_USED"] = "Flag of the DATA_PAYINFO answer of llRequestAgentData for payment information that was ever used. Halcyon keeps no payment information, so it is never set.",
            // The event goes to the scripts of the prim that was resized, root or child (SceneObjectPart.TriggerScriptChangedEvent, EventRouter.changed).
            ["CHANGED_SCALE"] = "Prim scale has changed. The scripts of the prim that was resized receive this event, the root prim or a child.",
            // HTTP_VERBOSE_THROTTLE is read and never used: a throttled request is only the null key, or status 420 with HTTP_EXTENDED_ERROR (ScriptsHttpRequests).
            ["HTTP_VERBOSE_THROTTLE"] = "Accepted and without effect: a request refused for exceeding the rate limit returns NULL_KEY (or, with HTTP_EXTENDED_ERROR, is answered by http_response with status 420) and says nothing on DEBUG_CHANNEL.",
            // No count of custom headers is held; the region's own headers and Content-Type are refused (HttpRequestOptions.ScriptCanChangeHeader) and a repeated header joins its values.
            ["HTTP_CUSTOM_HEADER"] = "Adds custom HTTP headers to the request, each as the header name and its value. A header given more than once has its values joined by a comma and a space. The Content-Type header (use HTTP_MIMETYPE) and the headers the region sets itself cannot be set this way.",
            // The header is sent only when the option is given a non-zero value (HttpRequestOptions.Parse).
            ["HTTP_PRAGMA_NO_CACHE"] = "Controls whether the 'Pragma: no-cache' header is sent with the HTTP request. The header is sent when the value is TRUE and is not sent by default.",
            // A space is allowed in the added text, which is put after the region's own agent text, up to HttpRequestOptions.MaxUserAgentLength characters (HttpRequestOptions.Parse).
            ["HTTP_USER_AGENT"] = "Appends a custom string to the default LSL User-Agent header value, after a space (e.g., 'My-Script-Name/1.0'). It must be at most 4096 characters long and hold no control character, or the request fails.",
            // The list is one comma-separated string, as llSetPrimMediaParams reads it (LSLSystemAPI.SetPrimMediaParams).
            ["PRIM_MEDIA_WHITELIST"] = "Gets or sets the media whitelist as a comma-separated string of URLs (up to 64 URLs or 1024 characters, whichever comes first).",
            // The flag is kept and read back and nothing else (ADR scripting/0008, LSLSystemAPI.SitFlags.cs).
            ["SIT_FLAG_NO_COLLIDE"] = "Sit flag that is kept and read back for this sit target. The region does nothing with it: a seated avatar's collision volume stays as it is.",
            // The sale takes the land only; PARCEL_SALE_OBJECTS TRUE is refused as PARCEL_SALE_ERROR_BAD_PARAMS (LSLSystemAPI.llSetParcelForSale).
            ["PARCEL_SALE_OBJECTS"] = "Option used with llSetParcelForSale. A sale in this region transfers the land and not the objects on it, so TRUE is refused with PARCEL_SALE_ERROR_BAD_PARAMS.",
            // Temporary objects are not counted apart: the answer is 0 (LSLSystemAPI.llGetParcelPrimCount).
            ["PARCEL_COUNT_TEMP"] = "Used with llGetParcelPrimCount. The region does not count temporary (temp-on-rez) objects apart, so the answer is 0.",
            // The parcel's setting is not read: the answer is always 1 (LSLSystemAPI.llGetParcelDetails).
            ["PARCEL_DETAILS_SEE_AVATARS"] = "Flag used with llGetParcelDetails for the avatar visibility setting of the parcel. The answer is always 1 (TRUE).",
            // An avatar's render weight, hover height and character time are not tracked (always 0), and the account level has two values (LSLSystemAPI.GetAgentDetails, AddAgentDetail).
            ["OBJECT_RENDER_WEIGHT"] = "Flag used with llGetObjectDetails to get the render weight of an avatar. The region receives no report of it from viewers, so the answer is always 0.",
            ["OBJECT_HOVER_HEIGHT"] = "Flag used with llGetObjectDetails to get the dynamic hover height of an avatar. The region does not track it, so the answer is always 0.0.",
            ["OBJECT_CHARACTER_TIME"] = "Flag used with llGetObjectDetails to get the average CPU time (in seconds) spent on navigation if the target is a pathfinding character. Halcyon has no pathfinding characters, so the answer is always 0.0.",
            ["OBJECT_ACCOUNT_LEVEL"] = "Flag used with llGetObjectDetails to retrieve an avatar's account level. Returns 0 for a Basic account, 5 for a Plus account, or -1 if the target is not an avatar.",
            // The script time is the mean of the last 16 event runs of each script, not a 30-minute average (LSLSystemAPI.AddExecutionTime, NUM_RUN_SAMPLES).
            ["OBJECT_SCRIPT_TIME"] = "Flag used with llGetObjectDetails to get the average script CPU time (in seconds) of the object's scripts, each taken over its last 16 event runs.",
            // Halcyon has no pathfinding: llGetObjectDetails answers OPT_AVATAR for an avatar, OPT_OTHER for a tree or grass and OPT_LEGACY_LINKSET for everything else (LSLSystemAPI.llGetObjectDetails, GetAgentDetails).
            ["OBJECT_PATHFINDING_TYPE"] = "Flag used with llGetObjectDetails to get the pathfinding type of an object in the region, returning an integer matching an OPT_* constant: OPT_AVATAR for an avatar, OPT_OTHER for a tree or grass and OPT_LEGACY_LINKSET for everything else.",
            ["OPT_OTHER"] = "Returned for trees and grass.",
            ["OPT_LEGACY_LINKSET"] = "Returned for every object that is not an avatar, a tree or grass.",
            ["OPT_CHARACTER"] = "Pathfinding type of a pathfinding character. Halcyon has no pathfinding, so it is never returned.",
            ["OPT_WALKABLE"] = "Pathfinding type of a walkable object. Halcyon has no pathfinding, so it is never returned.",
            ["OPT_STATIC_OBSTACLE"] = "Pathfinding type of a static obstacle. Halcyon has no pathfinding, so it is never returned.",
            ["OPT_MATERIAL_VOLUME"] = "Pathfinding type of a material volume. Halcyon has no pathfinding, so it is never returned.",
            ["OPT_EXCLUSION_VOLUME"] = "Pathfinding type of an exclusion volume. Halcyon has no pathfinding, so it is never returned.",
            // llGetSimStats answers the nine statistics the region measures and 0 for every other (SimStatsSample: 'anything not here is not measured and is answered as 0').
            ["SIM_STAT_PCT_CHARS_STEPPED"] = "Always returns 0: the region does not measure the percentage of pathfinding characters updated each frame.",
            ["SIM_STAT_PHYSICS_FPS"] = "Always returns 0: the region does not measure the physics simulation frames per second.",
            ["SIM_STAT_AGENT_UPDATES"] = "Always returns 0: the region does not measure the number of agent updates per second.",
            ["SIM_STAT_NET_MS"] = "Always returns 0: the region does not measure the time spent in the network segment of the frame.",
            ["SIM_STAT_PHYSICS_MS"] = "Always returns 0: the region does not measure the time spent in the physics segment of the frame.",
            ["SIM_STAT_AGENT_MS"] = "Always returns 0: the region does not measure the time spent in the agent segment of the frame.",
            ["SIM_STAT_IMAGE_MS"] = "Always returns 0: the region does not measure the time spent in the image segment of the frame.",
            ["SIM_STAT_ASSET_DOWNLOADS"] = "Always returns 0: the region does not measure the pending asset download count.",
            ["SIM_STAT_ASSET_UPLOADS"] = "Always returns 0: the region does not measure the pending asset upload count.",
            ["SIM_STAT_PHYSICS_STEP_MS"] = "Always returns 0: the region does not measure the average physics step time.",
            ["SIM_STAT_PHYSICS_SHAPE_MS"] = "Always returns 0: the region does not measure the average update time of the physics shape segment.",
            ["SIM_STAT_PHYSICS_OTHER_MS"] = "Always returns 0: the region does not measure the average update time of the physics other segment.",
            ["SIM_STAT_SCRIPT_EPS"] = "Always returns 0: the region does not measure the number of script events per second.",
            ["SIM_STAT_SPARE_MS"] = "Always returns 0: the region does not measure the spare time left after the frame.",
            ["SIM_STAT_SLEEP_MS"] = "Always returns 0: the region does not measure the time spent sleeping.",
            ["SIM_STAT_IO_PUMP_MS"] = "Always returns 0: the region does not measure the IO pump time.",
            ["SIM_STAT_SCRIPT_RUN_PCT"] = "Always returns 0: the region does not measure the percentage of scripts run during the frame.",
            ["SIM_STAT_AI_MS"] = "Always returns 0: the region does not measure the time spent on the AI step.",
            // llCastRay reads at most 16 hits and does not read RC_DETECT_PHANTOM; no error code is ever returned (LSLSystemAPI.llCastRay).
            ["RC_MAX_HITS"] = "Flag used with llCastRay to set the maximum number of hits to return (up to 16). To avoid performance issues, keep this value small.",
            ["RC_DETECT_PHANTOM"] = "Flag used with llCastRay. Accepted and without effect: the call does not read it.",
            ["RCERR_UNKNOWN"] = "Raycast error code. llCastRay never returns it here.",
            ["RCERR_SIM_PERF_LOW"] = "Raycast error code. llCastRay never returns it here: the region does not refuse a cast for its own performance.",
            ["RCERR_CAST_TIME_EXCEEDED"] = "Raycast error code. llCastRay never returns it here: casts have no time allowance.",
            // Nothing throttles the llReturnObjects* functions, so the code is never returned (LSLSystemAPI.llReturnObjectsByID).
            ["ERR_THROTTLED"] = "Return value code of the llReturnObject* functions. They are not throttled here, so it is never returned.",
            // An object's move is not tested against parcel entry, so the flag does nothing (RezParamSet, LSLSystemAPI.RezDerez).
            ["REZ_FLAG_DIE_ON_NOENTRY"] = "Rez flag that is accepted and without effect: an object is not tested against parcel entry.",
        };

        public static readonly IReadOnlyDictionary<string, string> Events = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // The grid's currency.
            ["money"] = "Triggered when a resident specified by id pays an amount of the grid's currency to the prim.",
            ["transaction_result"] = "Triggered when an asynchronous transfer of the grid's currency (such as llTransferLindenDollars) is completed. Passes transaction info id, success status, and CSV or error data.",
            // The region never raises moving_start or moving_end.
            ["moving_start"] = "Declared, but the region never raises it.",
            ["moving_end"] = "Declared, but the region never raises it.",
        };

        /// <summary>Argument tooltips Halcyon words itself, keyed by the function or event name, a dot and the argument's name.</summary>
        public static readonly IReadOnlyDictionary<string, string> Arguments = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // The grid's currency.
            ["llGiveMoney.amount"] = "Amount of the grid's currency to transfer (must be greater than 0).",
            ["llTransferLindenDollars.amount"] = "Amount of the grid's currency to transfer (must be greater than 0).",
            ["money.amount"] = "Amount of the grid's currency paid to the prim.",
            ["transaction_result.success"] = "Boolean. TRUE if the transfer succeeded, FALSE otherwise.",
            // The memory is fixed.
            ["llSetMemoryLimit.limit"] = "Integer memory limit in bytes; only 131072 (128 KiB), the memory every script has, is accepted.",
            // The text is used as it is: the key of an HMAC is the UTF-8 bytes of the string, not a decoded PEM (LSLSystemAPI.llHMAC).
            ["llHMAC.private_key"] = "Secret key to use for the HMAC hash, taken as the text it is and not decoded as PEM.",
            // The density may go down to Material.MIN_DENSITY, below one, so that a body can be less dense than air.
            ["llSetPhysicsMaterial.density"] = "Density float value in kg/m\u00B3 (range [0.1, 22587.0]).",
            // The alpha is held to 0.0 to 1.0.
            ["llSetAlpha.alpha"] = "Transparency value to set, from 0.0 (clear) to 1.0 (solid).",
            // A list has no limit of eight entries.
            ["llParseString2List.separators"] = "A list of strings representing separators to be discarded.",
            ["llParseString2List.spacers"] = "A list of strings representing spacers to be preserved in the list.",
            ["llParseStringKeepNulls.separators"] = "A list of strings representing separators to be discarded.",
            ["llParseStringKeepNulls.spacers"] = "A list of strings representing spacers to be preserved in the list.",
            // Only the region's own objects and avatars are reached.
            ["llGetObjectDetails.id"] = "UUID of the avatar or prim in the same region to query.",
            // Only a current username is found.
            ["llRequestUserKey.username"] = "Current username of the avatar to resolve.",
        };
    }
}
