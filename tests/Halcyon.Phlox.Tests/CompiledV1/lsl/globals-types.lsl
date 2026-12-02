// String, vector, rotation, float and integer globals changed by events.
string gLabel = "start";
vector gPos = <1.0, 2.0, 3.0>;
rotation gRot = <0.0, 0.0, 0.0, 1.0>;
float gScale = 1.5;
integer gFlags = 5;

default
{
    state_entry()
    {
        gPos = gPos * 2.0 + <0.5, 0.5, 0.5>;
        gRot = <0.0, 0.0, 0.7071068, 0.7071068> * gRot;
        gLabel = gLabel + "-" + (string)gFlags;
        llOwnerSay(gLabel + " " + (string)gPos + " " + (string)gScale);
    }

    touch_start(integer n)
    {
        gScale = gScale * 2.0;
        gFlags = gFlags << 2;
        gPos.z += 1.0;
        gLabel = llToUpper(gLabel);
        llOwnerSay(gLabel + " " + (string)gPos + " " + (string)gFlags + " " + (string)gScale);
    }

    link_message(integer sender, integer num, string str, key id)
    {
        gRot = gRot * llEuler2Rot(<0.0, 0.0, 0.5>);
        gFlags = gFlags | num;
        gLabel += str;
        llOwnerSay(gLabel + " " + (string)gFlags + " " + (string)gRot);
    }
}
