// The test vehicle of the crossing measurement (handoff brief 63, tests/Halcyon.ViewerTests/CrossingSmoothnessTests.cs, docs/crossings.md).
// A hovering sled: when an avatar sits on it, it waits a moment (the harness starts recording), then holds SPEED metres a second along its own x axis
// at HEADING degrees from east, with gravity cancelled, so that it flies straight over the border at a speed the test chooses. After LIFE seconds it removes itself.
// The harness replaces SPEED, HEADING and LIFE in the text before it saves the script into the prim.
float SPEED = 10.0;
float HEADING = 0.0;
float LIFE = 20.0;

integer phase;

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
            llSetTimerEvent(1.5);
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
            llSay(0, "driving");
            llSetTimerEvent(LIFE);
        }
        else
        {
            llDie();
        }
    }
}
