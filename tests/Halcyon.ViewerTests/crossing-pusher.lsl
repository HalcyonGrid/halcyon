// The pusher of the crossing measurement (handoff brief 63d-c stage C1, tests/Halcyon.ViewerTests/CrossingMeasurement.Velocity.cs, docs/crossings.md).
// An object its owner has rezzed beside the avatar. When the harness says "push" on PUSH_CHANNEL it gives the owner an impulse of SPEED metres a second along HEADING degrees from east,
// with UP metres a second straight up, as llPushObject does for any scripted push (the impulse is a momentum: the speed times the avatar's mass). The harness replaces SPEED, HEADING and UP in the text before it saves the script.
float SPEED = 8.0;
float HEADING = 0.0;
float UP = 0.0;
integer PUSH_CHANNEL = 7063;

default
{
    state_entry()
    {
        llListen(PUSH_CHANNEL, "", NULL_KEY, "");
        llSay(0, "ready");
    }

    listen(integer channel, string name, key id, string message)
    {
        if (message == "push")
        {
            float mass = llGetObjectMass(llGetOwner());
            float heading = HEADING * DEG_TO_RAD;
            vector impulse = <llCos(heading) * SPEED, llSin(heading) * SPEED, UP> * mass;
            llPushObject(llGetOwner(), impulse, ZERO_VECTOR, FALSE);
            llSay(0, "pushed");
        }
    }
}
