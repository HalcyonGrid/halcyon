// The camera functions (brief 105 batch S1-3), each used once: the table indexes llGetCameraAspect, llGetCameraFOV and llWorldPosToHUD (619 to 621) are part of the compiled script.
float gAspect;
float gFov;
vector gHud;

default
{
    state_entry()
    {
        llRequestPermissions(llGetOwner(), PERMISSION_TRACK_CAMERA);
    }

    run_time_permissions(integer perms)
    {
        gAspect = llGetCameraAspect();
        gFov = llGetCameraFOV();
        gHud = llWorldPosToHUD(llGetPos() + <0.0, 0.0, 2.0>);
    }
}
