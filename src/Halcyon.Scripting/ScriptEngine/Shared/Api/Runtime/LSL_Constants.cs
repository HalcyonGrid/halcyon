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
// LSL names its types in lower case; scripts and the compiler depend on them.
#pragma warning disable CS8981
using vector = Halcyon.Scripting.Shared.LSL_Types.Vector3;
using rotation = Halcyon.Scripting.Shared.LSL_Types.Quaternion;
#pragma warning restore CS8981
using LSLInteger = Halcyon.Scripting.Shared.LSL_Types.LSLInteger;

namespace Halcyon.Scripting.Shared.ScriptBase
{
    public partial class ScriptBaseClass : MarshalByRefObject
    {
        // LSL CONSTANTS
        public static readonly LSLInteger TRUE = new LSLInteger(1);
        public static readonly LSLInteger FALSE = new LSLInteger(0);

        public const int STATUS_PHYSICS = 1;
        public const int STATUS_ROTATE_X = 2;
        public const int STATUS_ROTATE_Y = 4;
        public const int STATUS_ROTATE_Z = 8;
        public const int STATUS_PHANTOM = 16;
        public const int STATUS_SANDBOX = 32;
        public const int STATUS_BLOCK_GRAB = 64;    // This prim alone; STATUS_BLOCK_GRAB_OBJECT is the whole object
        public const int STATUS_DIE_AT_EDGE = 128;
        public const int STATUS_RETURN_AT_EDGE = 256;
        public const int STATUS_CAST_SHADOWS = 512;
        public const int STATUS_BLOCK_GRAB_OBJECT = 1024;

        public const int AGENT = 1;
        public const int ACTIVE = 2;
        public const int PASSIVE = 4;
        public const int SCRIPTED = 8;

        public const int CONTROL_FWD = 1;
        public const int CONTROL_BACK = 2;
        public const int CONTROL_LEFT = 4;
        public const int CONTROL_RIGHT = 8;
        public const int CONTROL_UP = 16;
        public const int CONTROL_DOWN = 32;
        public const int CONTROL_ROT_LEFT = 256;
        public const int CONTROL_ROT_RIGHT = 512;
        public const int CONTROL_LBUTTON = 268435456;
        public const int CONTROL_ML_LBUTTON = 1073741824;

        //Permissions
        public const int PERMISSION_DEBIT = 2;
        public const int PERMISSION_TAKE_CONTROLS = 4;
        public const int PERMISSION_REMAP_CONTROLS = 8;
        public const int PERMISSION_TRIGGER_ANIMATION = 16;
        public const int PERMISSION_ATTACH = 32;
        public const int PERMISSION_RELEASE_OWNERSHIP = 64;
        public const int PERMISSION_CHANGE_LINKS = 128;
        public const int PERMISSION_CHANGE_JOINTS = 256;
        public const int PERMISSION_CHANGE_PERMISSIONS = 512;
        public const int PERMISSION_TRACK_CAMERA = 1024;
        public const int PERMISSION_CONTROL_CAMERA = 2048;
        public const int PERMISSION_TELEPORT = 4096;                    // 0x1000
        public const int PERMISSION_SILENT_ESTATE_MANAGEMENT = 16384;   // 0x4000
        public const int PERMISSION_OVERRIDE_ANIMATIONS = 32768;        // 0x8000
        public const int PERMISSION_RETURN_OBJECTS = 65536;             //0x10000
        public const int PERMISSION_PRIVILEGED_LAND_ACCESS = 524288;    // 0x80000: the parcel owner lets the script put the parcel up for sale
        public const int HAL_PERMISSION_FORCE_SIT = 0x20000;           // the viewers' own "Force your avatar to sit": the avatar lets the script seat it (llSitOnLink, ADR scripting/0008)
        public const int HAL_PERMISSION_TRANSFER_OWNERSHIP = 0x40000000; // the object's owner lets the script give the object to anyone else (llTransferOwnership, ADR scripting/0006)

        public const int AGENT_FLYING = 1;
        public const int AGENT_ATTACHMENTS = 2;
        public const int AGENT_SCRIPTED = 4;
        public const int AGENT_AUTOPILOT = 8192;
        public const int AGENT_AUTOMATED = 16384;
        public const int AGENT_BY_LEGACY_NAME = 1;
        public const int AGENT_BY_USERNAME = 16;
        public const int AGENT_MOUSELOOK = 8;
        public const int AGENT_SITTING = 16;
        public const int AGENT_ON_OBJECT = 32;
        public const int AGENT_AWAY = 64;
        public const int AGENT_WALKING = 128;
        public const int AGENT_IN_AIR = 256;
        public const int AGENT_TYPING = 512;
        public const int AGENT_CROUCHING = 1024;
        public const int AGENT_BUSY = 2048;
        public const int AGENT_ALWAYS_RUN = 4096;

        //Particle Systems
        public const int PSYS_PART_INTERP_COLOR_MASK = 1;
        public const int PSYS_PART_INTERP_SCALE_MASK = 2;
        public const int PSYS_PART_BOUNCE_MASK = 4;
        public const int PSYS_PART_WIND_MASK = 8;
        public const int PSYS_PART_FOLLOW_SRC_MASK = 16;
        public const int PSYS_PART_FOLLOW_VELOCITY_MASK = 32;
        public const int PSYS_PART_TARGET_POS_MASK = 64;
        public const int PSYS_PART_TARGET_LINEAR_MASK = 128;
        public const int PSYS_PART_EMISSIVE_MASK = 256;
        public const int PSYS_PART_RIBBON_MASK = 1024;
        public const int PSYS_PART_FLAGS = 0;
        public const int PSYS_PART_START_COLOR = 1;
        public const int PSYS_PART_START_ALPHA = 2;
        public const int PSYS_PART_END_COLOR = 3;
        public const int PSYS_PART_END_ALPHA = 4;
        public const int PSYS_PART_START_SCALE = 5;
        public const int PSYS_PART_END_SCALE = 6;
        public const int PSYS_PART_MAX_AGE = 7;
        public const int PSYS_SRC_ACCEL = 8;
        public const int PSYS_SRC_PATTERN = 9;
        public const int PSYS_SRC_INNERANGLE = 10;
        public const int PSYS_SRC_OUTERANGLE = 11;
        public const int PSYS_SRC_TEXTURE = 12;
        public const int PSYS_SRC_BURST_RATE = 13;
        public const int PSYS_SRC_BURST_PART_COUNT = 15;
        public const int PSYS_SRC_BURST_RADIUS = 16;
        public const int PSYS_SRC_BURST_SPEED_MIN = 17;
        public const int PSYS_SRC_BURST_SPEED_MAX = 18;
        public const int PSYS_SRC_MAX_AGE = 19;
        public const int PSYS_SRC_TARGET_KEY = 20;
        public const int PSYS_SRC_OMEGA = 21;
        public const int PSYS_SRC_ANGLE_BEGIN = 22;
        public const int PSYS_SRC_ANGLE_END = 23;
        public const int PSYS_SRC_PATTERN_DROP = 1;
        public const int PSYS_SRC_PATTERN_EXPLODE = 2;
        public const int PSYS_SRC_PATTERN_ANGLE = 4;
        public const int PSYS_SRC_PATTERN_ANGLE_CONE = 8;
        public const int PSYS_SRC_PATTERN_ANGLE_CONE_EMPTY = 16;
        public const int PSYS_PART_BLEND_FUNC_SOURCE = 24;
        public const int PSYS_PART_BLEND_FUNC_DEST = 25;
        public const int PSYS_PART_BF_ONE = 0;
        public const int PSYS_PART_BF_ZERO = 1;
        public const int PSYS_PART_BF_DEST_COLOR = 2;
        public const int PSYS_PART_BF_SOURCE_COLOR = 3;
        public const int PSYS_PART_BF_ONE_MINUS_DEST_COLOR = 4;
        public const int PSYS_PART_BF_ONE_MINUS_SOURCE_COLOR = 5;
        public const int PSYS_PART_BF_SOURCE_ALPHA = 7;
        public const int PSYS_PART_BF_ONE_MINUS_SOURCE_ALPHA = 9;

        public const int PSYS_PART_START_GLOW = 26;
        public const int PSYS_PART_END_GLOW = 27;



        public const int VEHICLE_TYPE_NONE = 0;
        public const int VEHICLE_TYPE_SLED = 1;
        public const int VEHICLE_TYPE_CAR = 2;
        public const int VEHICLE_TYPE_BOAT = 3;
        public const int VEHICLE_TYPE_AIRPLANE = 4;
        public const int VEHICLE_TYPE_BALLOON = 5;
        public const int VEHICLE_TYPE_SAILBOAT = 10001;
        public const int VEHICLE_TYPE_MOTORCYCLE = 10002;

        public const int VEHICLE_LINEAR_FRICTION_TIMESCALE = 16;
        public const int VEHICLE_ANGULAR_FRICTION_TIMESCALE = 17;
        public const int VEHICLE_LINEAR_MOTOR_DIRECTION = 18;
        public const int VEHICLE_LINEAR_MOTOR_OFFSET = 20;
        public const int VEHICLE_ANGULAR_MOTOR_DIRECTION = 19;
        public const int VEHICLE_HOVER_HEIGHT = 24;
        public const int VEHICLE_HOVER_EFFICIENCY = 25;
        public const int VEHICLE_HOVER_TIMESCALE = 26;
        public const int VEHICLE_BUOYANCY = 27;
        public const int VEHICLE_LINEAR_DEFLECTION_EFFICIENCY = 28;
        public const int VEHICLE_LINEAR_DEFLECTION_TIMESCALE = 29;
        public const int VEHICLE_LINEAR_MOTOR_TIMESCALE = 30;
        public const int VEHICLE_LINEAR_MOTOR_DECAY_TIMESCALE = 31;
        public const int VEHICLE_ANGULAR_DEFLECTION_EFFICIENCY = 32;
        public const int VEHICLE_ANGULAR_DEFLECTION_TIMESCALE = 33;
        public const int VEHICLE_ANGULAR_MOTOR_TIMESCALE = 34;
        public const int VEHICLE_ANGULAR_MOTOR_DECAY_TIMESCALE = 35;
        public const int VEHICLE_VERTICAL_ATTRACTION_EFFICIENCY = 36;
        public const int VEHICLE_VERTICAL_ATTRACTION_TIMESCALE = 37;
        public const int VEHICLE_BANKING_EFFICIENCY = 38;
        public const int VEHICLE_BANKING_MIX = 39;
        public const int VEHICLE_BANKING_TIMESCALE = 40;
        public const int VEHICLE_REFERENCE_FRAME = 44;
        public const int VEHICLE_FLAG_NO_DEFLECTION_UP = 1;
        public const int VEHICLE_FLAG_LIMIT_ROLL_ONLY = 2;
        public const int VEHICLE_FLAG_HOVER_WATER_ONLY = 4;
        public const int VEHICLE_FLAG_HOVER_TERRAIN_ONLY = 8;
        public const int VEHICLE_FLAG_HOVER_GLOBAL_HEIGHT = 16;
        public const int VEHICLE_FLAG_HOVER_UP_ONLY = 32;
        public const int VEHICLE_FLAG_LIMIT_MOTOR_UP = 64;
        public const int VEHICLE_FLAG_MOUSELOOK_STEER = 128;
        public const int VEHICLE_FLAG_MOUSELOOK_BANK = 256;
        public const int VEHICLE_FLAG_CAMERA_DECOUPLED = 512;
        public const int VEHICLE_FLAG_BLOCK_INTERFERENCE = 1024;

        public const int INVENTORY_ALL = -1;
        public const int INVENTORY_NONE = -1;
        public const int INVENTORY_TEXTURE = 0;
        public const int INVENTORY_SOUND = 1;
        public const int INVENTORY_LANDMARK = 3;
        public const int INVENTORY_CLOTHING = 5;
        public const int INVENTORY_OBJECT = 6;
        public const int INVENTORY_NOTECARD = 7;
        public const int INVENTORY_SCRIPT = 10;
        public const int INVENTORY_BODYPART = 13;
        public const int INVENTORY_ANIMATION = 20;
        public const int INVENTORY_GESTURE = 21;
        public const int INVENTORY_MATERIAL = 57;
        public const int INVENTORY_SETTING = 56;

        public const int ATTACH_CHEST = 1;
        public const int ATTACH_HEAD = 2;
        public const int ATTACH_LSHOULDER = 3;
        public const int ATTACH_RSHOULDER = 4;
        public const int ATTACH_LHAND = 5;
        public const int ATTACH_RHAND = 6;
        public const int ATTACH_LFOOT = 7;
        public const int ATTACH_RFOOT = 8;
        public const int ATTACH_BACK = 9;
        public const int ATTACH_PELVIS = 10;
        public const int ATTACH_MOUTH = 11;
        public const int ATTACH_CHIN = 12;
        public const int ATTACH_LEAR = 13;
        public const int ATTACH_REAR = 14;
        public const int ATTACH_LEYE = 15;
        public const int ATTACH_REYE = 16;
        public const int ATTACH_NOSE = 17;
        public const int ATTACH_RUARM = 18;
        public const int ATTACH_RLARM = 19;
        public const int ATTACH_LUARM = 20;
        public const int ATTACH_LLARM = 21;
        public const int ATTACH_RHIP = 22;
        public const int ATTACH_RULEG = 23;
        public const int ATTACH_RLLEG = 24;
        public const int ATTACH_LHIP = 25;
        public const int ATTACH_LULEG = 26;
        public const int ATTACH_LLLEG = 27;
        public const int ATTACH_BELLY = 28;
        public const int ATTACH_LEFT_PEC = 29;
        public const int ATTACH_RIGHT_PEC = 30;
        public const int ATTACH_HUD_CENTER_2 = 31;
        public const int ATTACH_HUD_TOP_RIGHT = 32;
        public const int ATTACH_HUD_TOP_CENTER = 33;
        public const int ATTACH_HUD_TOP_LEFT = 34;
        public const int ATTACH_HUD_CENTER_1 = 35;
        public const int ATTACH_HUD_BOTTOM_LEFT = 36;
        public const int ATTACH_HUD_BOTTOM = 37;
        public const int ATTACH_HUD_BOTTOM_RIGHT = 38;
        public const int ATTACH_NECK = 39;
        public const int ATTACH_AVATAR_CENTER = 40;
        // Bento Additions
        public const int ATTACH_LHAND_RING1 = 41;
        public const int ATTACH_RHAND_RING1 = 42;
        public const int ATTACH_TAIL_BASE = 43;
        public const int ATTACH_TAIL_TIP = 44;
        public const int ATTACH_LWING = 45;
        public const int ATTACH_RWING = 46;
        public const int ATTACH_FACE_JAW = 47;
        public const int ATTACH_FACE_LEAR = 48;
        public const int ATTACH_FACE_REAR = 49;
        public const int ATTACH_FACE_LEYE = 50;
        public const int ATTACH_FACE_REYE = 51;
        public const int ATTACH_FACE_TONGUE = 52;
        public const int ATTACH_GROIN = 53;
        public const int ATTACH_HIND_LFOOT = 54;
        public const int ATTACH_HIND_RFOOT = 55;
        public const int ATTACH_ANY_HUD = -1;

        // llGetAttachedListFiltered (brief 105 batch S1-2)
        public const int FILTER_INCLUDE = 1;
        public const int FILTER_FLAGS = 2;
        public const int BEACON_MAP = 1;   // llMapBeacon
        // linkset data (brief 105 batch S2-1): the returns of the write and delete functions, then the actions of the linkset_data event
        public const int LINKSETDATA_OK = 0;
        public const int LINKSETDATA_EMEMORY = 1;
        public const int LINKSETDATA_ENOKEY = 2;
        public const int LINKSETDATA_EPROTECTED = 3;
        public const int LINKSETDATA_NOTFOUND = 4;
        public const int LINKSETDATA_NOUPDATE = 5;
        public const int LINKSETDATA_RESET = 0;
        public const int LINKSETDATA_UPDATE = 1;
        public const int LINKSETDATA_DELETE = 2;
        public const int LINKSETDATA_MULTIDELETE = 3;
        public const int FILTER_FLAG_HUDS = 0x0001;

        public const int LAND_LEVEL = 0;
        public const int LAND_RAISE = 1;
        public const int LAND_LOWER = 2; 
        public const int LAND_SMOOTH = 3;
        public const int LAND_NOISE = 4;
        public const int LAND_REVERT = 5;
        public const int LAND_BRUSH_SMALL = 0;
        public const int LAND_BRUSH_MEDIUM = 1;
        public const int LAND_BRUSH_LARGE = 2;
        public const int LAND_SMALL_BRUSH = 1;
        public const int LAND_MEDIUM_BRUSH = 2;
        public const int LAND_LARGE_BRUSH = 3;

        //Agent Dataserver
        public const int DATA_ONLINE = 1;
        public const int DATA_NAME = 2;
        public const int DATA_BORN = 3;
        public const int DATA_RATING = 4;
        public const int DATA_SIM_POS = 5;
        public const int DATA_SIM_STATUS = 6;
        public const int DATA_SIM_RATING = 7;
        public const int DATA_PAYINFO = 8;
        public const int DATA_SIM_RELEASE = 128;
        public const int DATA_ACCOUNT_TYPE = 11001;
        public const int DATA_RESERVED_0 = 9;
        public const int PAYMENT_INFO_ON_FILE = 1;
        public const int PAYMENT_INFO_USED = 2;

        public const int ANIM_ON = 1;
        public const int LOOP = 2;
        public const int REVERSE = 4;
        public const int PING_PONG = 8;
        public const int SMOOTH = 16;
        public const int ROTATE = 32;
        public const int SCALE = 64;
        public const int ALL_SIDES = -1;
        public const int LINK_SET = -1;
        public const int LINK_ROOT = 1;
        public const int LINK_ALL_OTHERS = -2;
        public const int LINK_ALL_CHILDREN = -3;
        public const int LINK_THIS = -4;
        public const int CHANGED_INVENTORY = 1;
        public const int CHANGED_COLOR = 2;
        public const int CHANGED_SHAPE = 4;
        public const int CHANGED_SCALE = 8;
        public const int CHANGED_TEXTURE = 16;
        public const int CHANGED_LINK = 32;
        public const int CHANGED_ALLOWED_DROP = 64;
        public const int CHANGED_OWNER = 128;
        public const int CHANGED_REGION = 256;
        public const int CHANGED_TELEPORT = 512;
        public const int CHANGED_REGION_START = 1024;
        public const int CHANGED_REGION_RESTART = 1024;
        public const int CHANGED_MEDIA = 2048;
        public const int CHANGED_ANIMATION = 16384;
        public const int CHANGED_RENDER_MATERIAL = 4096;
        public const int TYPE_INVALID = 0;
        public const int TYPE_INTEGER = 1;
        public const int TYPE_FLOAT = 2;
        public const int TYPE_STRING = 3;
        public const int TYPE_KEY = 4;
        public const int TYPE_VECTOR = 5;
        public const int TYPE_ROTATION = 6;

        //XML RPC Remote Data Channel
        public const int REMOTE_DATA_CHANNEL = 1;
        public const int REMOTE_DATA_REQUEST = 2;
        public const int REMOTE_DATA_REPLY = 3;

        //llHTTPRequest
        public const int HTTP_METHOD = 0;
        public const int HTTP_MIMETYPE = 1;
        public const int HTTP_BODY_MAXLENGTH = 2;
        public const int HTTP_USER_AGENT = 7;
        public const int HTTP_ACCEPT = 8;
        public const int HTTP_EXTENDED_ERROR = 9;
        public const int HTTP_BODY_TRUNCATED = 0;
        public const int HTTP_VERIFY_CERT = 3;

        public const int PRIM_MATERIAL = 2;
        public const int PRIM_PHYSICS = 3;
        public const int PRIM_TEMP_ON_REZ = 4;
        public const int PRIM_PHANTOM = 5;
        public const int PRIM_POSITION = 6;
        public const int PRIM_SIZE = 7;
        public const int PRIM_ROTATION = 8;
        public const int PRIM_TYPE = 9;
        public const int PRIM_TEXTURE = 17;
        public const int PRIM_COLOR = 18;
        public const int PRIM_BUMP_SHINY = 19;
        public const int PRIM_FULLBRIGHT = 20;
        public const int PRIM_FLEXIBLE = 21;
        public const int PRIM_TEXGEN = 22;
        public const int PRIM_POINT_LIGHT = 23; // Huh?
        public const int PRIM_CAST_SHADOWS = 24; // Not implemented, here for completeness sake
        public const int PRIM_GLOW = 25;
        public const int PRIM_TEXT = 26;        // added by LL in server 1.38
        public const int PRIM_NAME = 27;        // added by LL in server 1.40
        public const int PRIM_DESC = 28;        // added by LL in server 1.40
        public const int PRIM_ROT_LOCAL = 29;   // added by LL in Oct 2010 thru Feb 2011 (JIRA SVC-93)
        public const int PRIM_PHYSICS_SHAPE_TYPE = 30;
        public const int PRIM_OMEGA = 32;
        public const int PRIM_POS_LOCAL = 33;
        public const int PRIM_LINK_TARGET = 34;
        public const int PRIM_SLICE = 35;
        public const int PRIM_SPECULAR = 36;
        public const int PRIM_NORMAL = 37;
        public const int PRIM_ALPHA_MODE = 38;
        public const int PRIM_ALLOW_UNSIT = 39;
        public const int PRIM_SCRIPTED_SIT_ONLY = 40;
        public const int PRIM_SIT_TARGET = 41;
        public const int PRIM_SIT_FLAGS = 50;
        public const int SIT_FLAG_SIT_TARGET = 0x1;
        public const int SIT_FLAG_ALLOW_UNSIT = 0x2;
        public const int SIT_FLAG_SCRIPTED_ONLY = 0x4;
        public const int SIT_FLAG_NO_COLLIDE = 0x10;
        public const int SIT_FLAG_NO_DAMAGE = 0x20;
        public const int SIT_OK = 1;
        public const int SIT_NO_SIT_TARGET = -3;
        public const int SIT_INVALID_AGENT = -4;
        public const int SIT_INVALID_LINK = -5;
        public const int SIT_NO_ACCESS = -6;
        public const int SIT_INVALID_OBJECT = -7;
        public const int HAL_SIT_NO_PERMISSION = -2;      // llSitOnLink: the avatar has not granted HAL_PERMISSION_FORCE_SIT (ADR scripting/0008)
        // Game-controller input (brief 123 item B8, batch S2-4, ADR scripting/0009): the 79 names with Second Life's values.
        public const int GAME_CONTROL_AXIS_LEFTX = 0;
        public const int GAME_CONTROL_AXIS_LEFTY = 1;
        public const int GAME_CONTROL_AXIS_RIGHTX = 2;
        public const int GAME_CONTROL_AXIS_RIGHTY = 3;
        public const int GAME_CONTROL_AXIS_TRIGGERLEFT = 4;
        public const int GAME_CONTROL_AXIS_TRIGGERRIGHT = 5;
        public const int GAME_CONTROL_BUTTON_A = 0x1;
        public const int GAME_CONTROL_BUTTON_B = 0x2;
        public const int GAME_CONTROL_BUTTON_X = 0x4;
        public const int GAME_CONTROL_BUTTON_Y = 0x8;
        public const int GAME_CONTROL_BUTTON_BACK = 0x10;
        public const int GAME_CONTROL_BUTTON_GUIDE = 0x20;
        public const int GAME_CONTROL_BUTTON_START = 0x40;
        public const int GAME_CONTROL_BUTTON_LEFTSTICK = 0x80;
        public const int GAME_CONTROL_BUTTON_RIGHTSTICK = 0x100;
        public const int GAME_CONTROL_BUTTON_LEFTSHOULDER = 0x200;
        public const int GAME_CONTROL_BUTTON_RIGHTSHOULDER = 0x400;
        public const int GAME_CONTROL_BUTTON_DPAD_UP = 0x800;
        public const int GAME_CONTROL_BUTTON_DPAD_DOWN = 0x1000;
        public const int GAME_CONTROL_BUTTON_DPAD_LEFT = 0x2000;
        public const int GAME_CONTROL_BUTTON_DPAD_RIGHT = 0x4000;
        public const int GAME_CONTROL_BUTTON_MISC1 = 0x8000;
        public const int GAME_CONTROL_BUTTON_PADDLE1 = 0x10000;
        public const int GAME_CONTROL_BUTTON_PADDLE2 = 0x20000;
        public const int GAME_CONTROL_BUTTON_PADDLE3 = 0x40000;
        public const int GAME_CONTROL_BUTTON_PADDLE4 = 0x80000;
        public const int GAME_CONTROL_BUTTON_TOUCHPAD = 0x100000;
        public const int GAME_CONTROL_BUTTON_SOUTH = 0x1;
        public const int GAME_CONTROL_BUTTON_EAST = 0x2;
        public const int GAME_CONTROL_BUTTON_WEST = 0x4;
        public const int GAME_CONTROL_BUTTON_NORTH = 0x8;
        public const int PERMISSION_GAME_CONTROL = 0x100000;
        public const int GAME_CONTROL_MODE_AVATAR = 0;
        public const int GAME_CONTROL_MODE_MOUSELOOK = 1;
        public const int GAME_CONTROL_MODE_FLYCAM = 2;
        public const int GAME_CONTROL_MODE_CAPTIVE = 3;
        public const int GAME_CONTROL_MODE_CURSOR = 4;
        public const int GAME_CONTROL_AXIS_STRAFE = 0;
        public const int GAME_CONTROL_AXIS_ADVANCE = 1;
        public const int GAME_CONTROL_AXIS_TURN = 2;
        public const int GAME_CONTROL_AXIS_LOOK = 3;
        public const int GAME_CONTROL_AXIS_RISE = 4;
        public const int GAME_CONTROL_AXIS_TRUCK = 0;
        public const int GAME_CONTROL_AXIS_DOLLY = 1;
        public const int GAME_CONTROL_AXIS_PAN = 2;
        public const int GAME_CONTROL_AXIS_TILT = 3;
        public const int GAME_CONTROL_AXIS_BOOM = 4;
        public const int GAME_CONTROL_AXIS_ROLL = 5;
        public const int GAME_CONTROL_AXIS_ZOOM = 6;
        public const int GAME_CONTROL_BUTTON_JUMP = 0x1;
        public const int GAME_CONTROL_BUTTON_CROUCH = 0x2;
        public const int GAME_CONTROL_BUTTON_SIT = 0x4;
        public const int GAME_CONTROL_BUTTON_TOGGLE_CURSOR = 0x10;
        public const int GAME_CONTROL_BUTTON_TOGGLE_SPEAK = 0x20;
        public const int GAME_CONTROL_BUTTON_TOGGLE_MOUSELOOK = 0x40;
        public const int GAME_CONTROL_BUTTON_TOGGLE_FLYCAM = 0x100;
        public const int GAME_CONTROL_BUTTON_ADVANCE_FORWARD = 0x800;
        public const int GAME_CONTROL_BUTTON_ADVANCE_BACK = 0x1000;
        public const int GAME_CONTROL_BUTTON_STRAFE_LEFT = 0x2000;
        public const int GAME_CONTROL_BUTTON_STRAFE_RIGHT = 0x4000;
        public const int GAME_CONTROL_BUTTON_CURSOR_BUTTON_LEFT = 0x200;
        public const int GAME_CONTROL_BUTTON_CURSOR_BUTTON_RIGHT = 0x400;
        public const int GAME_CONTROL_BUTTON_ZOOM_OUT = 0x1;
        public const int GAME_CONTROL_BUTTON_PAN_RIGHT = 0x2;
        public const int GAME_CONTROL_BUTTON_PAN_LEFT = 0x4;
        public const int GAME_CONTROL_BUTTON_ZOOM_IN = 0x8;
        public const int GAME_CONTROL_BUTTON_TOGGLE_ALT_ZOOM = 0x10;
        public const int GAME_CONTROL_BUTTON_TOGGLE_FOLLOW = 0x40;
        public const int GAME_CONTROL_BUTTON_RESET = 0x80;
        public const int GAME_CONTROL_BUTTON_ROLL_CCW = 0x200;
        public const int GAME_CONTROL_BUTTON_ROLL_CW = 0x400;
        public const int GAME_CONTROL_BUTTON_DOLLY_FORWARD = 0x800;
        public const int GAME_CONTROL_BUTTON_DOLLY_BACK = 0x1000;
        public const int GAME_CONTROL_BUTTON_TRUCK_LEFT = 0x2000;
        public const int GAME_CONTROL_BUTTON_TRUCK_RIGHT = 0x4000;
        public const int GAME_CONTROL_AXIS_LEFT_TRIGGER = 4;
        public const int GAME_CONTROL_AXIS_RIGHT_TRIGGER = 5;
        public const int GAME_CONTROL_BUTTON_SELECT = 0x10;
        public const int GAME_CONTROL_BUTTON_HOME = 0x20;
        public const int PRIM_CLICK_ACTION = 43;
        public const int PRIM_COLLISION_SOUND = 53;
        public const string COMBAT_LOG_ID = "45e0fcfa-2268-4490-a51c-3e51bdfe80d1";
        public const int COMBAT_CHANNEL = 2147483646;
        public const int DAMAGEABLE = 0x20;
        public const int DAMAGE_TYPE_IMPACT = -1;
        public const int DAMAGE_TYPE_GENERIC = 0;
        public const int DAMAGE_TYPE_ACID = 1;
        public const int DAMAGE_TYPE_BLUDGEONING = 2;
        public const int DAMAGE_TYPE_COLD = 3;
        public const int DAMAGE_TYPE_ELECTRIC = 4;
        public const int DAMAGE_TYPE_FIRE = 5;
        public const int DAMAGE_TYPE_FORCE = 6;
        public const int DAMAGE_TYPE_NECROTIC = 7;
        public const int DAMAGE_TYPE_PIERCING = 8;
        public const int DAMAGE_TYPE_POISON = 9;
        public const int DAMAGE_TYPE_PSYCHIC = 10;
        public const int DAMAGE_TYPE_RADIANT = 11;
        public const int DAMAGE_TYPE_SLASHING = 12;
        public const int DAMAGE_TYPE_SONIC = 13;
        public const int DAMAGE_TYPE_EMOTIONAL = 14;
        public const int OBJECT_HEALTH = 50;
        public const int OBJECT_DAMAGE = 51;
        public const int OBJECT_DAMAGE_TYPE = 52;
        public const int PRIM_DAMAGE = 51;
        public const int PRIM_HEALTH = 52;
        public const int REZ_DAMAGE = 8;
        public const int REZ_DAMAGE_TYPE = 12;
        public const int SOUND_PLAY = 0;
        public const int SOUND_LOOP = 1;
        public const int SOUND_TRIGGER = 2;
        public const int SOUND_SYNC = 4;

        public const int PRIM_GLTF_NORMAL = 45;
        public const int PRIM_GLTF_EMISSIVE = 46;
        public const int PRIM_GLTF_METALLIC_ROUGHNESS = 47;
        public const int PRIM_GLTF_BASE_COLOR = 48;
        public const int PRIM_RENDER_MATERIAL = 49;
        public const int PRIM_GLTF_ALPHA_MODE_OPAQUE = 0;
        public const int PRIM_GLTF_ALPHA_MODE_BLEND = 1;
        public const int PRIM_GLTF_ALPHA_MODE_MASK = 2;
        public const int OVERRIDE_GLTF_BASE_COLOR_FACTOR = 1;
        public const int OVERRIDE_GLTF_BASE_ALPHA = 2;
        public const int OVERRIDE_GLTF_BASE_ALPHA_MODE = 3;
        public const int OVERRIDE_GLTF_BASE_ALPHA_MASK = 4;
        public const int OVERRIDE_GLTF_BASE_DOUBLE_SIDED = 5;
        public const int OVERRIDE_GLTF_METALLIC_FACTOR = 6;
        public const int OVERRIDE_GLTF_ROUGHNESS_FACTOR = 7;
        public const int OVERRIDE_GLTF_EMISSIVE_FACTOR = 8;

        // large out of normal range value unlikely to conflict with future LL values
        /// \xrefitem lslconst "IW_PRIM_ALPHA" ""
        /// <tt>[ IW_PRIM_ALPHA, integer face, float alpha ]</tt>\n\n
        /// The alpha (opacity) of the specifed face.
        public const int IW_PRIM_ALPHA = 11001;
        /// \xrefitem lslconst "IW_PRIM_PROJECTOR" ""
        /// <tt>[ IW_PRIM_PROJECTOR, integer enabled, string texture, float field_of_view, float focus_dist, float ambience ]</tt> \n\n
        /// Get or set all the projector properties in one shot.\n
        /// See the following:
        /// \li \ref IW_PRIM_PROJECTOR_ENABLED
        /// \li \ref IW_PRIM_PROJECTOR_TEXTURE
        /// \li \ref IW_PRIM_PROJECTOR_FOV
        /// \li \ref IW_PRIM_PROJECTOR_FOCUS
        /// \li \ref IW_PRIM_PROJECTOR_AMBIENCE
        public const int IW_PRIM_PROJECTOR          = 11100;
        /// \xrefitem lslconst "IW_PRIM_PROJECTOR_ENABLED" ""
        /// <tt>[ IW_PRIM_PROJECTOR_ENABLED, integer enabled ]</tt>\n\n
        /// Whether or not the projector portion of the light source is active.
        public const int IW_PRIM_PROJECTOR_ENABLED  = 11101;
        /// \lslconstant{IW_PRIM_PROJECTOR_TEXTURE}
        /// <tt>[ IW_PRIM_PROJECTOR_TEXTURE, string texture ]</tt>\n\n
        /// The texture the projector emits.\n
        /// \n
        /// You can use either the UUID of a texture or the name of a texture that is in the inventory of the same prim as the script.
        public const int IW_PRIM_PROJECTOR_TEXTURE  = 11102;
        /// \xrefitem lslconst "IW_PRIM_PROJECTOR_FOV" ""
        /// <tt>[ IW_PRIM_PROJECTOR_FOV, float field_of_view ]</tt>\n\n
        /// The field of view, in radians, the projector emits. Must be between 0.0 and 3.0 inclusive.
        public const int IW_PRIM_PROJECTOR_FOV      = 11103;
        /// \xrefitem lslconst "IW_PRIM_PROJECTOR_FOCUS" ""
        /// <tt>[ IW_PRIM_PROJECTOR_FOCUS, float focus_dist ]</tt>\n\n
        /// The distance, in meters, at which the projected texture starts to blur.
        public const int IW_PRIM_PROJECTOR_FOCUS    = 11104;
        /// \xrefitem lslconst "IW_PRIM_PROJECTOR_AMBIENCE" ""
        /// <tt>[ IW_PRIM_PROJECTOR_AMBIENCE, float ambience ]</tt>\n\n
        /// The amount of testure-controlled light to put on all faces with the FOV and range of the light. Cannot be negative.
        public const int IW_PRIM_PROJECTOR_AMBIENCE = 11105;

        public const int PRIM_TEXGEN_DEFAULT = 0;
        public const int PRIM_TEXGEN_PLANAR = 1;

        public const int PRIM_TYPE_BOX = 0;
        public const int PRIM_TYPE_CYLINDER = 1;
        public const int PRIM_TYPE_PRISM = 2;
        public const int PRIM_TYPE_SPHERE = 3;
        public const int PRIM_TYPE_TORUS = 4;
        public const int PRIM_TYPE_TUBE = 5;
        public const int PRIM_TYPE_RING = 6;
        public const int PRIM_TYPE_SCULPT = 7;

        public const int PRIM_HOLE_DEFAULT = 0;
        public const int PRIM_HOLE_CIRCLE = 16;
        public const int PRIM_HOLE_SQUARE = 32;
        public const int PRIM_HOLE_TRIANGLE = 48;

        public const int PRIM_MATERIAL_STONE = 0;
        public const int PRIM_MATERIAL_METAL = 1;
        public const int PRIM_MATERIAL_GLASS = 2;
        public const int PRIM_MATERIAL_WOOD = 3;
        public const int PRIM_MATERIAL_FLESH = 4;
        public const int PRIM_MATERIAL_PLASTIC = 5;
        public const int PRIM_MATERIAL_RUBBER = 6;
        public const int PRIM_MATERIAL_LIGHT = 7;

        public const int PRIM_SHINY_NONE = 0;
        public const int PRIM_SHINY_LOW = 1;
        public const int PRIM_SHINY_MEDIUM = 2;
        public const int PRIM_SHINY_HIGH = 3;
        public const int PRIM_BUMP_NONE = 0;
        public const int PRIM_BUMP_BRIGHT = 1;
        public const int PRIM_BUMP_DARK = 2;
        public const int PRIM_BUMP_WOOD = 3;
        public const int PRIM_BUMP_BARK = 4;
        public const int PRIM_BUMP_BRICKS = 5;
        public const int PRIM_BUMP_CHECKER = 6;
        public const int PRIM_BUMP_CONCRETE = 7;
        public const int PRIM_BUMP_TILE = 8;
        public const int PRIM_BUMP_STONE = 9;
        public const int PRIM_BUMP_DISKS = 10;
        public const int PRIM_BUMP_GRAVEL = 11;
        public const int PRIM_BUMP_BLOBS = 12;
        public const int PRIM_BUMP_SIDING = 13;
        public const int PRIM_BUMP_LARGETILE = 14;
        public const int PRIM_BUMP_STUCCO = 15;
        public const int PRIM_BUMP_SUCTION = 16;
        public const int PRIM_BUMP_WEAVE = 17;

        public const int PRIM_SCULPT_TYPE_SPHERE = 1;
        public const int PRIM_SCULPT_TYPE_TORUS = 2;
        public const int PRIM_SCULPT_TYPE_PLANE = 3;
        public const int PRIM_SCULPT_TYPE_CYLINDER = 4;
        public const int PRIM_SCULPT_FLAG_INVERT = 64;
        public const int PRIM_SCULPT_FLAG_MIRROR = 128;
        public const int PRIM_SCULPT_TYPE_MESH = 5;
        public const int PRIM_SCULPT_TYPE_MASK = 7;
        public const int PRIM_SCULPT_FLAG_ANIMESH = 32;
        public const int PRIM_PROJECTOR = 42;
        public const int PRIM_REFLECTION_PROBE = 44;
        public const int PRIM_REFLECTION_PROBE_BOX = 1;
        public const int PRIM_REFLECTION_PROBE_DYNAMIC = 2;
        public const int PRIM_REFLECTION_PROBE_MIRROR = 4;

        public const int PRIM_PHYSICS_SHAPE_PRIM = 0;
        public const int PRIM_PHYSICS_SHAPE_NONE = 1;
        public const int PRIM_PHYSICS_SHAPE_CONVEX = 2;

        public const int PRIM_ALPHA_MODE_NONE = 0;
        public const int PRIM_ALPHA_MODE_BLEND = 1;
        public const int PRIM_ALPHA_MODE_MASK = 2;
        public const int PRIM_ALPHA_MODE_EMISSIVE = 3;

        public const int MASK_BASE = 0;
        public const int MASK_OWNER = 1;
        public const int MASK_GROUP = 2;
        public const int MASK_EVERYONE = 3;
        public const int MASK_NEXT = 4;
        public const int MASK_COMBINED = 16;

        public const int PERM_TRANSFER = 8192;
        public const int PERM_MODIFY = 16384;
        public const int PERM_COPY = 32768;
        public const int PERM_MOVE = 524288;
        public const int PERM_ALL = 2147483647;

        public const int PARCEL_MEDIA_COMMAND_STOP = 0;
        public const int PARCEL_MEDIA_COMMAND_PAUSE = 1;
        public const int PARCEL_MEDIA_COMMAND_PLAY = 2;
        public const int PARCEL_MEDIA_COMMAND_LOOP = 3;
        public const int PARCEL_MEDIA_COMMAND_TEXTURE = 4;
        public const int PARCEL_MEDIA_COMMAND_URL = 5;
        public const int PARCEL_MEDIA_COMMAND_TIME = 6;
        public const int PARCEL_MEDIA_COMMAND_AGENT = 7;
        public const int PARCEL_MEDIA_COMMAND_UNLOAD = 8;
        public const int PARCEL_MEDIA_COMMAND_AUTO_ALIGN = 9;
        public const int PARCEL_MEDIA_COMMAND_TYPE = 10;
        public const int PARCEL_MEDIA_COMMAND_SIZE = 11;
        public const int PARCEL_MEDIA_COMMAND_DESC = 12;

        public const int PARCEL_FLAG_ALLOW_FLY = 0x1;                           // parcel allows flying
        public const int PARCEL_FLAG_ALLOW_SCRIPTS = 0x2;                       // parcel allows outside scripts
        public const int PARCEL_FLAG_ALLOW_LANDMARK = 0x8;                      // parcel allows landmarks to be created
        public const int PARCEL_FLAG_ALLOW_TERRAFORM = 0x10;                    // parcel allows anyone to terraform the land
        public const int PARCEL_FLAG_ALLOW_DAMAGE = 0x20;                       // parcel allows damage
        public const int PARCEL_FLAG_ALLOW_CREATE_OBJECTS = 0x40;               // parcel allows anyone to create objects
        public const int PARCEL_FLAG_USE_ACCESS_GROUP = 0x100;                  // parcel limits access to a group
        public const int PARCEL_FLAG_USE_ACCESS_LIST = 0x200;                   // parcel limits access to a list of residents
        public const int PARCEL_FLAG_USE_BAN_LIST = 0x400;                      // parcel uses a ban list, including restricting access based on payment info
        public const int PARCEL_FLAG_USE_LAND_PASS_LIST = 0x800;                // parcel allows passes to be purchased
        public const int PARCEL_FLAG_LOCAL_SOUND_ONLY = 0x8000;                 // parcel restricts spatialized sound to the parcel
        public const int PARCEL_FLAG_RESTRICT_PUSHOBJECT = 0x200000;            // parcel restricts llPushObject
        public const int PARCEL_FLAG_ALLOW_GROUP_SCRIPTS = 0x2000000;           // parcel allows scripts owned by group
        public const int PARCEL_FLAG_ALLOW_CREATE_GROUP_OBJECTS = 0x4000000;    // parcel allows group object creation
        public const int PARCEL_FLAG_ALLOW_ALL_OBJECT_ENTRY = 0x8000000;        // parcel allows objects owned by any user to enter
        public const int PARCEL_FLAG_ALLOW_GROUP_OBJECT_ENTRY = 0x10000000;     // parcel allows with the same group to enter

        public const int REGION_FLAG_ALLOW_DAMAGE = 0x1;                        // region is entirely damage enabled
        public const int REGION_FLAG_FIXED_SUN = 0x10;                          // region has a fixed sun position
        public const int REGION_FLAG_BLOCK_TERRAFORM = 0x40;                    // region terraforming disabled
        public const int REGION_FLAG_SANDBOX = 0x100;                           // region is a sandbox
        public const int REGION_FLAG_DISABLE_COLLISIONS = 0x1000;               // region has disabled collisions
        public const int REGION_FLAG_DISABLE_PHYSICS = 0x4000;                  // region has disabled physics
        public const int REGION_FLAG_BLOCK_FLY = 0x80000;                       // region blocks flying
        public const int REGION_FLAG_ALLOW_DIRECT_TELEPORT = 0x100000;          // region allows direct teleports
        public const int REGION_FLAG_RESTRICT_PUSHOBJECT = 0x400000;            // region restricts llPushObject

        public static readonly LSLInteger PAY_HIDE = new LSLInteger(-1);
        public static readonly LSLInteger PAY_DEFAULT = new LSLInteger(-2);

        public const string NULL_KEY = "00000000-0000-0000-0000-000000000000";
        public const string EOF = "\n\n\n";
        public const string NAK = "\n\u0015\n";
        public const double PI = 3.14159274f;
        public const double TWO_PI = 6.28318548f;
        public const double PI_BY_TWO = 1.57079637f;
        public const double DEG_TO_RAD = 0.01745329238f;
        public const double RAD_TO_DEG = 57.29578f;
        public const double SQRT2 = 1.414213538f;
        public const int STRING_TRIM_HEAD = 1;
        public const int STRING_TRIM_TAIL = 2;
        public const int STRING_TRIM = 3;
        public const int LIST_STAT_RANGE = 0;
        public const int LIST_STAT_MIN = 1;
        public const int LIST_STAT_MAX = 2;
        public const int LIST_STAT_MEAN = 3;
        public const int LIST_STAT_MEDIAN = 4;
        public const int LIST_STAT_STD_DEV = 5;
        public const int LIST_STAT_SUM = 6;
        public const int LIST_STAT_SUM_SQUARES = 7;
        public const int LIST_STAT_NUM_COUNT = 8;
        public const int LIST_STAT_GEOMETRIC_MEAN = 9;
        public const int LIST_STAT_HARMONIC_MEAN = 100;

        //ParcelPrim Categories
        public const int PARCEL_COUNT_TOTAL = 0;
        public const int PARCEL_COUNT_OWNER = 1;
        public const int PARCEL_COUNT_GROUP = 2;
        public const int PARCEL_COUNT_OTHER = 3;
        public const int PARCEL_COUNT_SELECTED = 4;
        public const int PARCEL_COUNT_TEMP = 5;

        public const int DEBUG_CHANNEL = 0x7FFFFFFF;
        public const int PUBLIC_CHANNEL = 0x00000000;

        // http://wiki.secondlife.com/wiki/LlGetObjectDetails
        public const int OBJECT_NAME = 1;
        public const int OBJECT_DESC = 2;
        public const int OBJECT_POS = 3;
        public const int OBJECT_ROT = 4;
        public const int OBJECT_VELOCITY = 5;
        public const int OBJECT_OWNER = 6;
        public const int OBJECT_GROUP = 7;
        public const int OBJECT_CREATOR = 8;
        public const int OBJECT_RUNNING_SCRIPT_COUNT = 9;
        public const int OBJECT_TOTAL_SCRIPT_COUNT = 10;
        public const int OBJECT_SCRIPT_MEMORY = 11;     // http://wiki.secondlife.com/wiki/LSL_Script_Memory
        public const int OBJECT_SCRIPT_TIME = 12;
        public const int OBJECT_PRIM_EQUIVALENCE = 13;
        public const int OBJECT_SERVER_COST = 14;       // http://wiki.secondlife.com/wiki/Mesh/Mesh_Server_Weight
        public const int OBJECT_STREAMING_COST = 15;    // http://wiki.secondlife.com/wiki/Mesh/Mesh_Streaming_Cost
        public const int OBJECT_PHYSICS_COST = 16;      // http://wiki.secondlife.com/wiki/Mesh/Mesh_physics
        public const int OBJECT_CHARACTER_TIME = 17;
        public const int OBJECT_ROOT = 18;
        public const int OBJECT_ATTACHED_POINT = 19;
        public const int OBJECT_PATHFINDING_TYPE = 20;
        public const int OBJECT_PHYSICS = 21;
        public const int OBJECT_PHANTOM = 22;
        public const int OBJECT_TEMP_ON_REZ = 23;
        public const int OBJECT_RENDER_WEIGHT = 24;
        public const int OBJECT_HOVER_HEIGHT = 25;
        public const int OBJECT_BODY_SHAPE_TYPE = 26;
        public const int OBJECT_LAST_OWNER_ID = 27;
        public const int OBJECT_CLICK_ACTION = 28;
        // llGetObjectDetails details added by brief 105 batch S1-2
        public const int OBJECT_OMEGA = 29;
        public const int OBJECT_PRIM_COUNT = 30;
        public const int OBJECT_TOTAL_INVENTORY_COUNT = 31;
        public const int OBJECT_GROUP_TAG = 33;
        public const int OBJECT_TEMP_ATTACHED = 34;
        public const int OBJECT_CREATION_TIME = 36;
        public const int OBJECT_SIT_COUNT = 38;
        public const int OBJECT_ANIMATED_COUNT = 39;
        public const int OBJECT_ANIMATED_SLOTS_AVAILABLE = 40;
        public const int OBJECT_ACCOUNT_LEVEL = 41;
        public const int OBJECT_MATERIAL = 42;
        public const int OBJECT_MASS = 43;
        public const int OBJECT_TEXT = 44;
        public const int OBJECT_REZ_TIME = 45;
        public const int REZ_PARAM = 0;
        public const int REZ_FLAGS = 1;
        public const int REZ_POS = 2;
        public const int REZ_ROT = 3;
        public const int REZ_VEL = 4;
        public const int REZ_ACCEL = 5;
        public const int REZ_OMEGA = 7;
        public const int REZ_SOUND = 9;
        public const int REZ_SOUND_COLLIDE = 10;
        public const int REZ_LOCK_AXES = 11;
        public const int REZ_PARAM_STRING = 13;
        public const int REZ_FLAG_TEMP = 1;
        public const int REZ_FLAG_PHYSICAL = 2;
        public const int REZ_FLAG_PHANTOM = 4;
        public const int REZ_FLAG_DIE_ON_COLLIDE = 8;
        public const int REZ_FLAG_DIE_ON_NOENTRY = 16;
        public const int REZ_FLAG_NO_COLLIDE_OWNER = 32;
        public const int REZ_FLAG_NO_COLLIDE_FAMILY = 64;
        public const int REZ_FLAG_BLOCK_GRAB_OBJECT = 128;
        public const int DEREZ_DIE = 0;
        public const int DEREZ_MAKE_TEMP = 1;
        public const int DEREZ_TO_INVENTORY = 2;
        public const int OBJECT_REZZER_KEY = 32;
        public const int OBJECT_LINK_NUMBER = 46;
        public const int OBJECT_SCALE = 47;
        public const int OBJECT_TEXT_COLOR = 48;
        public const int OBJECT_TEXT_ALPHA = 49;
        public const int OBJECT_PERMS = 53;
        public const int OBJECT_PERMS_COMBINED = 54;
        public const int OBJECT_VOLUME_DETECT = 56;
        public const int OBJECT_SELECT_COUNT = 37;
        public const int OBJECT_LOCKED = 55;
        public const int OBJECT_UNKNOWN_DETAIL = -1;
        public const int IW_OBJECT_SCRIPT_MEMORY_USED = 10001;

        // Values for llGetObjectDetails(OBJECT_PATHFINDING_TYPE) above
        public const int OPT_OTHER = -1;            // Attachments, Linden trees & grass
        public const int OPT_LEGACY_LINKSET = 0;    // Movable obstacles, movable phantoms, physical, and volumedetect objects
        public const int OPT_AVATAR = 1;            // Avatars
        public const int OPT_CHARACTER = 2;         // Pathfinding characters
        public const int OPT_WALKABLE = 3;          // Walkable objects
        public const int OPT_STATIC_OBSTACLE = 4;   // Static obstacles
        public const int OPT_MATERIAL_VOLUME = 5;   // Material volumes
        public const int OPT_EXCLUSION_VOLUME = 6;

        // Can not be public const?
        public static readonly vector ZERO_VECTOR = new vector(0.0, 0.0, 0.0);
        public static readonly rotation ZERO_ROTATION = new rotation(0.0, 0.0, 0.0, 1.0);

        // constants for llSetCameraParams
        public const int CAMERA_PITCH = 0;
        public const int CAMERA_FOCUS_OFFSET = 1;
        public const int CAMERA_FOCUS_OFFSET_X = 2;
        public const int CAMERA_FOCUS_OFFSET_Y = 3;
        public const int CAMERA_FOCUS_OFFSET_Z = 4;
        public const int CAMERA_POSITION_LAG = 5;
        public const int CAMERA_FOCUS_LAG = 6;
        public const int CAMERA_DISTANCE = 7;
        public const int CAMERA_BEHINDNESS_ANGLE = 8;
        public const int CAMERA_BEHINDNESS_LAG = 9;
        public const int CAMERA_POSITION_THRESHOLD = 10;
        public const int CAMERA_FOCUS_THRESHOLD = 11;
        public const int CAMERA_ACTIVE = 12;
        public const int CAMERA_POSITION = 13;
        public const int CAMERA_POSITION_X = 14;
        public const int CAMERA_POSITION_Y = 15;
        public const int CAMERA_POSITION_Z = 16;
        public const int CAMERA_FOCUS = 17;
        public const int CAMERA_FOCUS_X = 18;
        public const int CAMERA_FOCUS_Y = 19;
        public const int CAMERA_FOCUS_Z = 20;
        public const int CAMERA_POSITION_LOCKED = 21;
        public const int CAMERA_FOCUS_LOCKED = 22;

        // constants for llGetParcelDetails
        public const int PARCEL_DETAILS_NAME = 0;
        public const int PARCEL_DETAILS_DESC = 1;
        public const int PARCEL_DETAILS_OWNER = 2;
        public const int PARCEL_DETAILS_GROUP = 3;
        public const int PARCEL_DETAILS_AREA = 4;
        public const int PARCEL_DETAILS_ID = 5;
        public const int PARCEL_DETAILS_SEE_AVATARS = 6;
        public const int PARCEL_DETAILS_PRIM_CAPACITY = 7;
        public const int PARCEL_DETAILS_PRIM_USED = 8;
        public const int PARCEL_DETAILS_LANDING_POINT = 9;
        public const int PARCEL_DETAILS_LANDING_LOOKAT = 10;
        public const int PARCEL_DETAILS_TP_ROUTING = 11;
        public const int PARCEL_DETAILS_FLAGS = 12;
        public const int PARCEL_DETAILS_SCRIPT_DANGER = 13;
        public const int PARCEL_SALE_OK = 0;
        public const int PARCEL_SALE_ERROR_NO_PARCEL = 1;
        public const int PARCEL_SALE_PRICE = 1;
        public const int PARCEL_SALE_AGENT = 2;
        public const int PARCEL_SALE_ERROR_NO_PERMISSIONS = 2;
        public const int PARCEL_SALE_ERROR_IN_ESCROW = 3;
        public const int PARCEL_SALE_OBJECTS = 3;
        public const int PARCEL_SALE_ERROR_INVALID_PRICE = 4;
        public const int PARCEL_SALE_ERROR_BAD_PARAMS = 5;
        public const int TP_ROUTING_BLOCKED = 0;
        public const int TP_ROUTING_LANDINGP = 1;
        public const int TP_ROUTING_FREE = 2;
        public const int TERRAIN_DETAIL_1 = 0;
        public const int TERRAIN_DETAIL_2 = 1;
        public const int TERRAIN_DETAIL_3 = 2;
        public const int TERRAIN_DETAIL_4 = 3;
        public const int TERRAIN_HEIGHT_RANGE_SW = 4;
        public const int TERRAIN_HEIGHT_RANGE_SE = 5;
        public const int TERRAIN_HEIGHT_RANGE_NW = 6;
        public const int TERRAIN_HEIGHT_RANGE_NE = 7;
        public const int TERRAIN_PBR_SCALE_1 = 8;
        public const int TERRAIN_PBR_SCALE_2 = 9;
        public const int TERRAIN_PBR_SCALE_3 = 10;
        public const int TERRAIN_PBR_SCALE_4 = 11;
        public const int TERRAIN_PBR_ROTATION_1 = 12;
        public const int TERRAIN_PBR_ROTATION_2 = 13;
        public const int TERRAIN_PBR_ROTATION_3 = 14;
        public const int TERRAIN_PBR_ROTATION_4 = 15;
        public const int TERRAIN_PBR_OFFSET_1 = 16;
        public const int TERRAIN_PBR_OFFSET_2 = 17;
        public const int TERRAIN_PBR_OFFSET_3 = 18;
        public const int TERRAIN_PBR_OFFSET_4 = 19;
        public const int SIM_STAT_PCT_CHARS_STEPPED = 0;
        public const int SIM_STAT_PHYSICS_FPS = 1;
        public const int SIM_STAT_AGENT_UPDATES = 2;
        public const int SIM_STAT_FRAME_MS = 3;
        public const int SIM_STAT_NET_MS = 4;
        public const int SIM_STAT_OTHER_MS = 5;
        public const int SIM_STAT_PHYSICS_MS = 6;
        public const int SIM_STAT_AGENT_MS = 7;
        public const int SIM_STAT_IMAGE_MS = 8;
        public const int SIM_STAT_SCRIPT_MS = 9;
        public const int SIM_STAT_AGENT_COUNT = 10;
        public const int SIM_STAT_CHILD_AGENT_COUNT = 11;
        public const int SIM_STAT_ACTIVE_SCRIPT_COUNT = 12;
        public const int SIM_STAT_PACKETS_IN = 13;
        public const int SIM_STAT_PACKETS_OUT = 14;
        public const int SIM_STAT_ASSET_DOWNLOADS = 15;
        public const int SIM_STAT_ASSET_UPLOADS = 16;
        public const int SIM_STAT_UNACKED_BYTES = 17;
        public const int SIM_STAT_PHYSICS_STEP_MS = 18;
        public const int SIM_STAT_PHYSICS_SHAPE_MS = 19;
        public const int SIM_STAT_PHYSICS_OTHER_MS = 20;
        public const int SIM_STAT_SCRIPT_EPS = 21;
        public const int SIM_STAT_SPARE_MS = 22;
        public const int SIM_STAT_SLEEP_MS = 23;
        public const int SIM_STAT_IO_PUMP_MS = 24;
        public const int SIM_STAT_SCRIPT_RUN_PCT = 25;
        public const int SIM_STAT_AI_MS = 26;

        // llGiveAgentInventory and llTransferOwnership (brief 123 item B3): the options and the answers
        public const int TRANSFER_BAD_OPTS = -1;
        public const int TRANSFER_BAD_ROOT = -5;
        public const int TRANSFER_DEST = 0;
        public const int TRANSFER_FLAGS = 1;
        public const int TRANSFER_FLAG_COPY = 4;
        public const int TRANSFER_FLAG_RESERVED = 1;
        public const int TRANSFER_FLAG_TAKE = 2;
        public const int TRANSFER_NO_ATTACHMENT = -7;
        public const int TRANSFER_NO_ITEMS = -4;
        public const int TRANSFER_NO_PERMS = -6;
        public const int TRANSFER_NO_TARGET = -2;
        public const int TRANSFER_OK = 0;
        public const int TRANSFER_THROTTLE = -3;

        // constants for llSetClickAction
        public const int CLICK_ACTION_NONE = 0;
        public const int CLICK_ACTION_TOUCH = 0;
        public const int CLICK_ACTION_SIT = 1;
        public const int CLICK_ACTION_BUY = 2;
        public const int CLICK_ACTION_PAY = 3;
        public const int CLICK_ACTION_OPEN = 4;
        public const int CLICK_ACTION_PLAY = 5;
        public const int CLICK_ACTION_OPEN_MEDIA = 6;
        public const int CLICK_ACTION_ZOOM = 7;
        public const int CLICK_ACTION_DISABLED = 8;
        public const int CLICK_ACTION_IGNORE = 9;

        // constants for the llDetectedTouch* functions
        public const int TOUCH_INVALID_FACE = -1;
        public static readonly vector TOUCH_INVALID_TEXCOORD = new vector(-1.0, -1.0, 0.0);
        public static readonly vector TOUCH_INVALID_VECTOR = ZERO_VECTOR;

        // constants for llGetPrimMediaParams/llSetPrimMediaParams
        public const int PRIM_MEDIA_ALT_IMAGE_ENABLE = 0;
        public const int PRIM_MEDIA_CONTROLS = 1;
        public const int PRIM_MEDIA_CURRENT_URL = 2;
        public const int PRIM_MEDIA_HOME_URL = 3;
        public const int PRIM_MEDIA_AUTO_LOOP = 4;
        public const int PRIM_MEDIA_AUTO_PLAY = 5;
        public const int PRIM_MEDIA_AUTO_SCALE = 6;
        public const int PRIM_MEDIA_AUTO_ZOOM = 7;
        public const int PRIM_MEDIA_FIRST_CLICK_INTERACT = 8;
        public const int PRIM_MEDIA_WIDTH_PIXELS = 9;
        public const int PRIM_MEDIA_HEIGHT_PIXELS = 10;
        public const int PRIM_MEDIA_WHITELIST_ENABLE = 11;
        public const int PRIM_MEDIA_WHITELIST = 12;
        public const int PRIM_MEDIA_PERMS_INTERACT = 13;
        public const int PRIM_MEDIA_PERMS_CONTROL = 14;

        public const int PRIM_MEDIA_CONTROLS_STANDARD = 0;
        public const int PRIM_MEDIA_CONTROLS_MINI = 1;
        public const int PRIM_MEDIA_MAX_HEIGHT_PIXELS = 2048;
        public const int PRIM_MEDIA_MAX_URL_LENGTH = 1024;
        public const int PRIM_MEDIA_MAX_WHITELIST_COUNT = 64;
        public const int PRIM_MEDIA_MAX_WHITELIST_SIZE = 1024;
        public const int PRIM_MEDIA_MAX_WIDTH_PIXELS = 2048;
        public const int PRIM_MEDIA_PARAM_MAX = 14;

        public const int PRIM_MEDIA_PERM_NONE = 0;
        public const int PRIM_MEDIA_PERM_OWNER = 1;
        public const int PRIM_MEDIA_PERM_GROUP = 2;
        public const int PRIM_MEDIA_PERM_ANYONE = 4;

        // extra constants for llSetPrimMediaParams
        public static readonly LSLInteger LSL_STATUS_OK = new LSLInteger(0);
        public static readonly LSLInteger LSL_STATUS_MALFORMED_PARAMS = new LSLInteger(1000);
        public static readonly LSLInteger LSL_STATUS_TYPE_MISMATCH = new LSLInteger(1001);
        public static readonly LSLInteger LSL_STATUS_BOUNDS_ERROR = new LSLInteger(1002);
        public static readonly LSLInteger LSL_STATUS_NOT_FOUND = new LSLInteger(1003);
        public static readonly LSLInteger LSL_STATUS_NOT_SUPPORTED = new LSLInteger(1004);
        public static readonly LSLInteger LSL_STATUS_INTERNAL_ERROR = new LSLInteger(1999);
        public static readonly LSLInteger LSL_STATUS_WHITELIST_FAILED = new LSLInteger(2001);

        // Constants for default textures
        public const string TEXTURE_BLANK = "5748decc-f629-461c-9a36-a35a221fe21f";
        public const string TEXTURE_DEFAULT = "89556747-24cb-43ed-920b-47caed15465f";
        public const string TEXTURE_PLYWOOD = "89556747-24cb-43ed-920b-47caed15465f";
        public const string TEXTURE_TRANSPARENT = "8dcd4a48-2d37-4909-9f78-f7a9eb4ef903";
        public const string TEXTURE_MEDIA = "8b5fec65-8d8d-9dc5-cda8-8fdf2716e361";
        public const string IMG_USE_BAKED_HEAD = "5a9f4a74-30f2-821c-b88d-70499d3e7183";
        public const string IMG_USE_BAKED_UPPER = "ae2de45c-d252-50b8-5c6e-19f39ce79317";
        public const string IMG_USE_BAKED_LOWER = "24daea5f-0539-cfcf-047f-fbc40b2786ba";
        public const string IMG_USE_BAKED_EYES = "52cc6bb6-2ee5-e632-d3ad-50197b1dcb8a";
        public const string IMG_USE_BAKED_SKIRT = "43529ce8-7faa-ad92-165a-bc4078371687";
        public const string IMG_USE_BAKED_HAIR = "09aac1fb-6bce-0bee-7d44-caac6dbb6c63";
        public const string IMG_USE_BAKED_LEFTARM = "ff62763f-d60a-9855-890b-0c96f8f8cd98";
        public const string IMG_USE_BAKED_LEFTLEG = "8e915e25-31d1-cc95-ae08-d58a47488251";
        public const string IMG_USE_BAKED_AUX1 = "9742065b-19b5-297c-858a-29711d539043";
        public const string IMG_USE_BAKED_AUX2 = "03642e83-2bd1-4eb9-34b4-4c47ed586d2d";
        public const string IMG_USE_BAKED_AUX3 = "edd51b77-fc10-ce7a-4b3d-011dfc349e4f";

        // llGetAgentList and iwGetAgentList scopes
        public const int AGENT_LIST_PARCEL = 1;
        public const int AGENT_LIST_PARCEL_OWNER = 2;
        public const int AGENT_LIST_REGION = 4;

        // For llManageEstateAccess: Second Life's bit mask values (compiler-output version 2; version 1 inlined 0 to 5: see LSLSystemAPI.LegacyEstateAccessAction).
        public const int ESTATE_ACCESS_ALLOWED_AGENT_ADD = 4;
        public const int ESTATE_ACCESS_ALLOWED_AGENT_REMOVE = 8;
        public const int ESTATE_ACCESS_ALLOWED_GROUP_ADD = 16;
        public const int ESTATE_ACCESS_ALLOWED_GROUP_REMOVE = 32;
        public const int ESTATE_ACCESS_BANNED_AGENT_ADD = 64;
        public const int ESTATE_ACCESS_BANNED_AGENT_REMOVE = 128;
        /// \xrefitem lslconst "ESTATE_ACCESS_QUERY_CAN_MANAGE" ""
        /// Whether the script can manage the estate.
        public const int ESTATE_ACCESS_QUERY_CAN_MANAGE = 11000;
        /// \xrefitem lslconst "ESTATE_ACCESS_QUERY_ALLOWED_AGENT" ""
        /// Whether the script can ...
        public const int ESTATE_ACCESS_QUERY_ALLOWED_AGENT = 11001;
        /// \xrefitem lslconst "ESTATE_ACCESS_QUERY_ALLOWED_GROUP" ""
        /// Whether the script can ...
        public const int ESTATE_ACCESS_QUERY_ALLOWED_GROUP = 11002;
        /// \xrefitem lslconst "ESTATE_ACCESS_QUERY_BANNED_AGENT" ""
        /// Whether the script can ban agents.
        public const int ESTATE_ACCESS_QUERY_BANNED_AGENT = 11003;

        // llJsonXXX
        public const string JSON_INVALID = "\uFDD0"; 
        public const string JSON_OBJECT = "\uFDD1";
        public const string JSON_ARRAY = "\uFDD2";
        public const string JSON_NUMBER = "\uFDD3";
        public const string JSON_STRING = "\uFDD4";
        public const string JSON_NULL = "\uFDD5";
        public const string JSON_TRUE = "\uFDD6";
        public const string JSON_FALSE = "\uFDD7";
        public const string JSON_DELETE = "\uFDD8";

        public const int JSON_APPEND = -1;

        // llSetContentType content types
        public const int CONTENT_TYPE_TEXT  = 0;
        public const int CONTENT_TYPE_HTML  = 1;
        public const int CONTENT_TYPE_XML   = 2;
        public const int CONTENT_TYPE_XHTML = 3;
        public const int CONTENT_TYPE_ATOM  = 4;
        public const int CONTENT_TYPE_JSON  = 5;
        public const int CONTENT_TYPE_LLSD  = 6;
        public const int CONTENT_TYPE_FORM  = 7;
        public const int CONTENT_TYPE_RSS   = 8;

        // iwSetWind types
        public const int WIND_SPEED_DEFAULT = 0;
        public const int WIND_SPEED_FIXED = 1;

        public const int RC_REJECT_TYPES = 0;
        public const int RC_DETECT_PHANTOM = 1;
        public const int RC_DATA_FLAGS = 2;
        public const int RC_MAX_HITS = 3;

        public const int RC_REJECT_AGENTS = 1;
        public const int RC_REJECT_PHYSICAL = 2;
        public const int RC_REJECT_NONPHYSICAL = 4;
        public const int RC_REJECT_LAND = 8;

        public const int RC_GET_NORMAL = 1;
        public const int RC_GET_ROOT_KEY = 2;
        public const int RC_GET_LINK_NUM = 4;

        public const int RCERR_UNKNOWN = -1;
        public const int RCERR_SIM_PERF_LOW = -2;
        public const int RCERR_CAST_TIME_EXCEEDED = -3;

        public const int KFM_ROTATION = 1;
        public const int KFM_TRANSLATION = 2;

        public const int KFM_COMMAND = 0;
        public const int KFM_MODE = 1;
        public const int KFM_DATA = 2;

        public const int KFM_FORWARD = 0;
        public const int KFM_LOOP = 1;
        public const int KFM_PING_PONG = 2;
        public const int KFM_REVERSE = 3;

        public const int KFM_CMD_PLAY = 0;
        public const int KFM_CMD_STOP = 1;
        public const int KFM_CMD_PAUSE = 2;

        public const int BOT_ERROR = -3;
        public const int BOT_USER_NOT_FOUND = -2;
        public const int BOT_NOT_FOUND = -1;
        public const int BOT_SUCCESS = 0;

        public const int BOT_ALLOW_RUNNING = 1;
        public const int BOT_ALLOW_FLYING = 2;
        public const int BOT_ALLOW_JUMPING = 3;
        public const int BOT_FOLLOW_OFFSET = 4;
        public const int BOT_REQUIRES_LINE_OF_SIGHT = 5;
        public const int BOT_START_FOLLOWING_DISTANCE = 6;
        public const int BOT_STOP_FOLLOWING_DISTANCE = 7;
        public const int BOT_LOST_AVATAR_DISTANCE = 8;

        public const int BOT_TRAVELMODE_WALK = 1;
        public const int BOT_TRAVELMODE_RUN = 2;
        public const int BOT_TRAVELMODE_FLY = 3;
        public const int BOT_TRAVELMODE_TELEPORT = 4;
        public const int BOT_TRAVELMODE_WAIT = 5;

        public const int BOT_MOVEMENT_TYPE = 0;
        public const int BOT_MOVEMENT_TELEPORT_AFTER = 1;

        public const int BOT_MOVEMENT_FLAG_NONE = 0;
        public const int BOT_MOVEMENT_FLAG_FOLLOW_INDEFINITELY = 1;

        public const int BOT_CREATE_DEFAULT = 0;
        public const int BOT_CREATE_NO_OWNER = 1;

        public const int BOT_MOVE_COMPLETE = 1;
        public const int BOT_MOVE_UPDATE = 2;
        public const int BOT_MOVE_FAILED = 3;
        public const int BOT_MOVE_AVATAR_LOST = 4;

        public const int BOT_WANDER_MOVEMENT_TYPE = 1;
        public const int BOT_WANDER_TIME_BETWEEN_NODES = 2;

        public const int BOT_ABOUT_TEXT = 1;
        public const int BOT_EMAIL = 2;
        public const int BOT_IMAGE_UUID = 3;
        public const int BOT_PROFILE_URL = 4;

        // Return codes for iwDeliverInventory and iwDeliverInventoryList
        public const int IW_DELIVER_OK = 0;
        public const int IW_DELIVER_BADKEY = 1;
        public const int IW_DELIVER_MUTED = 2;
        public const int IW_DELIVER_ITEM = 3;
        public const int IW_DELIVER_PRIM = 4;
        public const int IW_DELIVER_USER = 5;
        public const int IW_DELIVER_PERM = 6;
        public const int IW_DELIVER_NONE = 7;

        // Used by llReturnObjectsByOwner
        public const int OBJECT_RETURN_PARCEL = 1;
        public const int OBJECT_RETURN_PARCEL_OWNER = 2;
        public const int OBJECT_RETURN_REGION = 4;

        // Returned by llReturnObjectsByOwner and llReturnObjectsByID
        public const int ERR_GENERIC = -1;
        public const int ERR_PARCEL_PERMISSIONS = -2;
        public const int ERR_MALFORMED_PARAMS = -3;
        public const int ERR_RUNTIME_PERMISSIONS = -4;
        public const int ERR_THROTTLED = -5;

        // llScriptProfiler
        public const int PROFILE_NONE = 0;
        public const int PROFILE_SCRIPT_MEMORY = 1;

        // llGetEnvironment: the rules (the Second Life LSL wiki's values)
        public const int SKY_AMBIENT = 0;
        public const int SKY_TEXTURE_DEFAULTS = 1;
        public const int SKY_CLOUDS = 2;
        public const int SKY_DOME = 4;
        public const int SKY_GAMMA = 5;
        public const int SKY_GLOW = 6;
        public const int SKY_LIGHT = 8;
        public const int SKY_MOON = 9;
        public const int SKY_PLANET = 10;
        public const int SKY_REFRACTION = 11;
        public const int SKY_STAR_BRIGHTNESS = 13;
        public const int SKY_SUN = 14;
        public const int SKY_TRACKS = 15;
        public const int SKY_REFLECTION_PROBE_AMBIANCE = 24;
        public const int WATER_BLUR_MULTIPLIER = 100;
        public const int WATER_FOG = 101;
        public const int WATER_FRESNEL = 102;
        public const int WATER_TEXTURE_DEFAULTS = 103;
        public const int WATER_NORMAL_SCALE = 104;
        public const int WATER_REFRACTION = 105;
        public const int WATER_WAVE_DIRECTION = 106;
        public const int ENVIRONMENT_DAYINFO = 200;

        // llSetEnvironment: the rules only it takes (the Second Life LSL wiki's values), and what it returns
        public const int SKY_CLOUD_TEXTURE = 19;
        public const int SKY_MOON_TEXTURE = 20;
        public const int SKY_SUN_TEXTURE = 21;
        public const int SKY_BLUE = 22;
        public const int SKY_HAZE = 23;
        public const int WATER_NORMAL_TEXTURE = 107;
        public const int ENV_OK = 1;
        public const int ENV_NO_ENVIRONMENT = -3;
        public const int ENV_INVALID_RULE = -5;
        public const int ENV_VALIDATION_FAIL = -6;
        public const int ENV_THROTTLE = -8;
        public const int ENV_NO_PERMISSIONS = -9;
    }
}

/** @page lslconst LSL Constants
 * @brief A listing of most, if not all, constants available in Halcyon.
 * 
 * Please note that this is a work in progress, and not every constant may be listed,
 * nor is it likely that each has a solid description.
 * In fact it's likely that most of what you'll find here are Halcyon-specific extentions to what LL has defined.
 * 
 * Please reference the <a href="http://wiki.secondlife.com/wiki/Category:LSL_Constants">SecondLife® Wiki's Constants listing</a> for the details on constants that may not be defined here.
 */
