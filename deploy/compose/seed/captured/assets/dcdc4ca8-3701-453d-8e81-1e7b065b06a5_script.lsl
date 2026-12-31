//start_unprocessed_text
/*/|/ Put this script in the vehicle's root prim, with local +X facing forward.
float FORWARD_SPEED = 8.0;
float REVERSE_SPEED = 4.0;
float TURN_SPEED = 0.9;
vector SEAT_OFFSET = <0.0, 0.0, 0.6>;

key driver = NULL_KEY;
integer rideStarted;

key firstSitter()
{
    /|/ Halcyon appends seated avatars to the prim links in sit order.
    integer primCount = llGetObjectPrimCount(llGetKey());
    if (primCount > 0 && llGetNumberOfPrims() > primCount)
        return llGetLinkKey(primCount + 1);
    return NULL_KEY;
}

updateDriver()
{
    key first = firstSitter();
    if (driver != NULL_KEY && driver != first)
    {
        driver = NULL_KEY;
        if (llGetPermissions() & PERMISSION_TAKE_CONTROLS)
            llReleaseControls();
        llSetVehicleVectorParam(VEHICLE_LINEAR_MOTOR_DIRECTION, ZERO_VECTOR);
        llSetVehicleVectorParam(VEHICLE_ANGULAR_MOTOR_DIRECTION, ZERO_VECTOR);
        llSetStatus(STATUS_PHYSICS, FALSE);
    }

    if (first == NULL_KEY)
        rideStarted = FALSE;
    else if (!rideStarted)
    {
        rideStarted = TRUE;
        driver = first;
        llRequestPermissions(driver, PERMISSION_TAKE_CONTROLS);
    }
}

default
{
    state_entry()
    {
        llSetStatus(STATUS_PHYSICS, FALSE);
        llSitTarget(SEAT_OFFSET, ZERO_ROTATION);
        /|/ If reset while occupied, wait for the vehicle to empty.
        rideStarted = (firstSitter() != NULL_KEY);
    }

    changed(integer flags)
    {
        if (flags & CHANGED_LINK)
            updateDriver();
    }

    run_time_permissions(integer permissions)
    {
        if (!(permissions & PERMISSION_TAKE_CONTROLS) || driver == NULL_KEY
            || llGetPermissionsKey() != driver || firstSitter() != driver)
            return;

        llSetStatus(STATUS_PHYSICS, TRUE);
        llSetVehicleType(VEHICLE_TYPE_CAR);
        llSetVehicleVectorParam(VEHICLE_LINEAR_FRICTION_TIMESCALE, <1.5, 0.1, 10.0>);
        llSetVehicleFloatParam(VEHICLE_ANGULAR_MOTOR_DECAY_TIMESCALE, 1.0);
        llTakeControls(CONTROL_FWD | CONTROL_BACK | CONTROL_LEFT | CONTROL_RIGHT
            | CONTROL_ROT_LEFT | CONTROL_ROT_RIGHT, TRUE, FALSE);
    }

    control(key agent, integer held, integer changedBits)
    {
        if (driver == NULL_KEY || agent != driver)
            return;

        float throttle = 0.0;
        float turn = 0.0;
        if (held & CONTROL_FWD)
            throttle += FORWARD_SPEED;
        if (held & CONTROL_BACK)
            throttle -= REVERSE_SPEED;
        if (held & (CONTROL_LEFT | CONTROL_ROT_LEFT))
            turn += TURN_SPEED;
        if (held & (CONTROL_RIGHT | CONTROL_ROT_RIGHT))
            turn -= TURN_SPEED;

        llSetVehicleVectorParam(VEHICLE_LINEAR_MOTOR_DIRECTION, <throttle, 0.0, 0.0>);
        llSetVehicleVectorParam(VEHICLE_ANGULAR_MOTOR_DIRECTION, <0.0, 0.0, turn>);
    }
}
*/
//end_unprocessed_text
//nfo_preprocessor_version 0
//program_version Firestorm-private 7.4.0.263452042 - Test User
//last_compiled 12/13/2026 17:43:18
//mono





float FORWARD_SPEED = 8.0;
float REVERSE_SPEED = 4.0;
float TURN_SPEED = 0.9;
vector SEAT_OFFSET = <0.0, 0.0, 0.6>;

key driver = NULL_KEY;
integer rideStarted;

updateDriver()
{
    key first = firstSitter();
    if (driver != NULL_KEY && driver != first)
    {
        driver = NULL_KEY;
        if (llGetPermissions() & PERMISSION_TAKE_CONTROLS)
            llReleaseControls();
        llSetVehicleVectorParam(VEHICLE_LINEAR_MOTOR_DIRECTION, ZERO_VECTOR);
        llSetVehicleVectorParam(VEHICLE_ANGULAR_MOTOR_DIRECTION, ZERO_VECTOR);
        llSetStatus(STATUS_PHYSICS, FALSE);
    }

    if (first == NULL_KEY)
        rideStarted = FALSE;
    else if (!rideStarted)
    {
        rideStarted = TRUE;
        driver = first;
        llRequestPermissions(driver, PERMISSION_TAKE_CONTROLS);
    }
}

key firstSitter()
{
    
    integer primCount = llGetObjectPrimCount(llGetKey());
    if (primCount > 0 && llGetNumberOfPrims() > primCount)
        return llGetLinkKey(primCount + 1);
    return NULL_KEY;
}

default
{
    state_entry()
    {
        llSetStatus(STATUS_PHYSICS, FALSE);
        llSitTarget(SEAT_OFFSET, ZERO_ROTATION);
        
        rideStarted = (firstSitter() != NULL_KEY);
    }

    changed(integer flags)
    {
        if (flags & CHANGED_LINK)
            updateDriver();
    }

    run_time_permissions(integer permissions)
    {
        if (!(permissions & PERMISSION_TAKE_CONTROLS) || driver == NULL_KEY
            || llGetPermissionsKey() != driver || firstSitter() != driver)
            return;

        llSetStatus(STATUS_PHYSICS, TRUE);
        llSetVehicleType(VEHICLE_TYPE_CAR);
        llSetVehicleVectorParam(VEHICLE_LINEAR_FRICTION_TIMESCALE, <1.5, 0.1, 10.0>);
        llSetVehicleFloatParam(VEHICLE_ANGULAR_MOTOR_DECAY_TIMESCALE, 1.0);
        llTakeControls(CONTROL_FWD | CONTROL_BACK | CONTROL_LEFT | CONTROL_RIGHT
            | CONTROL_ROT_LEFT | CONTROL_ROT_RIGHT, TRUE, FALSE);
    }

    control(key agent, integer held, integer changedBits)
    {
        if (driver == NULL_KEY || agent != driver)
            return;

        float throttle = 0.0;
        float turn = 0.0;
        if (held & CONTROL_FWD)
            throttle += FORWARD_SPEED;
        if (held & CONTROL_BACK)
            throttle -= REVERSE_SPEED;
        if (held & (CONTROL_LEFT | CONTROL_ROT_LEFT))
            turn += TURN_SPEED;
        if (held & (CONTROL_RIGHT | CONTROL_ROT_RIGHT))
            turn -= TURN_SPEED;

        llSetVehicleVectorParam(VEHICLE_LINEAR_MOTOR_DIRECTION, <throttle, 0.0, 0.0>);
        llSetVehicleVectorParam(VEHICLE_ANGULAR_MOTOR_DIRECTION, <0.0, 0.0, turn>);
    }
}

