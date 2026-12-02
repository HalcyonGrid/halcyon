// The test vehicle of the crossing measurement (handoff brief 63, tests/Halcyon.ViewerTests/CrossingMeasurement.cs, docs/crossings.md).
// A hovering sled: when an avatar sits on it, it waits a moment (the harness starts recording), then holds SPEED metres a second along its own x axis
// at HEADING degrees from east, with gravity cancelled, so that it flies straight over the border at a speed the test chooses. After LIFE seconds it removes itself.
// The harness replaces SPEED, HEADING, LIFE and STEERABLE in the text before it saves the script into the prim.
//
// STEERABLE (handoff brief 63c-0, the turn at the border): with 1 the sled also asks the driver for PERMISSION_TAKE_CONTROLS, takes CONTROL_ROT_LEFT (the controls pass on to the avatar as well,
// so the region's own record of the driver's controls still shows the key) and, on the key going down, turns left for TURN_TIME seconds at TURN_RATE radians a second with the angular motor,
// once. The sled's rotation is then free about z. With 0 (every guard) the script is what it always was: the extra lines do not run.
float SPEED = 10.0;
float HEADING = 0.0;
float LIFE = 20.0;
integer STEERABLE = 0;
float TURN_RATE = 0.9;
float TURN_TIME = 0.6;

integer phase;
integer turning;
float turnEnds;

default
{
    state_entry()
    {
        llSitTarget(<0.0, 0.0, 0.6>, ZERO_ROTATION);
        llSay(0, "ready");
    }

    changed(integer change)
    {
        if ((change & CHANGED_LINK) && llAvatarOnSitTarget() != NULL_KEY && phase == 0)
        {
            phase = 1;
            llSay(0, "seated");
            if (STEERABLE)
                llRequestPermissions(llAvatarOnSitTarget(), PERMISSION_TAKE_CONTROLS);
            llSetTimerEvent(1.5);
        }
    }

    run_time_permissions(integer perms)
    {
        if (perms & PERMISSION_TAKE_CONTROLS)
        {
            llTakeControls(CONTROL_ROT_LEFT, TRUE, TRUE);
            llSay(0, "controls");
        }
    }

    control(key id, integer level, integer edge)
    {
        if (STEERABLE && !turning && phase == 2 && (level & edge & CONTROL_ROT_LEFT))
        {
            turning = 1;
            turnEnds = llGetTime() + TURN_TIME;
            llSetVehicleVectorParam(VEHICLE_ANGULAR_MOTOR_DIRECTION, <0.0, 0.0, TURN_RATE>);
            llSay(0, "turn");
        }
    }

    timer()
    {
        if (phase == 1)
        {
            phase = 2;
            llSetRot(llEuler2Rot(<0.0, 0.0, HEADING * DEG_TO_RAD>));
            llSetStatus(STATUS_PHYSICS, TRUE);
            llSetVehicleType(VEHICLE_TYPE_SLED);
            llSetBuoyancy(1.0);
            llSetStatus(STATUS_ROTATE_X | STATUS_ROTATE_Y | STATUS_ROTATE_Z, FALSE);
            llSetVehicleFlags(VEHICLE_FLAG_HOVER_GLOBAL_HEIGHT);
            vector here = llGetPos();
            llSetVehicleFloatParam(VEHICLE_HOVER_HEIGHT, here.z);
            llSetVehicleFloatParam(VEHICLE_HOVER_EFFICIENCY, 1.0);
            llSetVehicleFloatParam(VEHICLE_HOVER_TIMESCALE, 0.3);
            llSetVehicleFloatParam(VEHICLE_LINEAR_MOTOR_TIMESCALE, 1.0);
            llSetVehicleFloatParam(VEHICLE_LINEAR_MOTOR_DECAY_TIMESCALE, 1000.0);
            llSetVehicleVectorParam(VEHICLE_ANGULAR_FRICTION_TIMESCALE, <0.1, 0.1, 0.1>);
            llSetVehicleVectorParam(VEHICLE_LINEAR_MOTOR_DIRECTION, <SPEED, 0.0, 0.0>);
            if (STEERABLE)
            {
                // free about z, a quick motor so that the heading of the velocity follows the body, and no friction fighting the turn
                llSetStatus(STATUS_ROTATE_Z, TRUE);
                llSetVehicleFloatParam(VEHICLE_LINEAR_MOTOR_TIMESCALE, 0.3);
                llSetVehicleFloatParam(VEHICLE_ANGULAR_MOTOR_TIMESCALE, 0.2);
                llSetVehicleFloatParam(VEHICLE_ANGULAR_MOTOR_DECAY_TIMESCALE, 1000.0);
                llSetVehicleVectorParam(VEHICLE_ANGULAR_FRICTION_TIMESCALE, <1000.0, 1000.0, 1000.0>);
                llResetTime();
                llSay(0, "driving");
                llSetTimerEvent(0.05);
            }
            else
            {
                llSay(0, "driving");
                llSetTimerEvent(LIFE);
            }
        }
        else if (STEERABLE)
        {
            float t = llGetTime();
            if (turning == 1 && t >= turnEnds)
            {
                turning = 2;
                llSetVehicleVectorParam(VEHICLE_ANGULAR_MOTOR_DIRECTION, ZERO_VECTOR);
            }
            if (t >= LIFE)
                llDie();
        }
        else
        {
            llDie();
        }
    }
}
