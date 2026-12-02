// The rez and derez functions (brief 105 batch S1-4), each used once: the table indexes llRezObjectWithParams, llGetStartString, llDerezObject and llDetectedRezzer (622 to 625) and the
// REZ_*, REZ_FLAG_*, DEREZ_* and OBJECT_REZZER_KEY constants are part of the compiled script.
key gRezzed;
string gStart;
integer gDerezzed;
key gRezzer;
list gDetails;

default
{
    state_entry()
    {
        gRezzed = llRezObjectWithParams("bullet", [
            REZ_PARAM, 7,
            REZ_FLAGS, REZ_FLAG_TEMP | REZ_FLAG_PHYSICAL | REZ_FLAG_PHANTOM | REZ_FLAG_DIE_ON_COLLIDE | REZ_FLAG_DIE_ON_NOENTRY | REZ_FLAG_NO_COLLIDE_OWNER | REZ_FLAG_NO_COLLIDE_FAMILY | REZ_FLAG_BLOCK_GRAB_OBJECT,
            REZ_POS, <1.0, 0.0, 0.5>, TRUE, FALSE,
            REZ_ROT, ZERO_ROTATION, TRUE,
            REZ_VEL, <10.0, 0.0, 0.0>, TRUE, FALSE,
            REZ_ACCEL, <0.0, 0.0, 1.0>, FALSE,
            REZ_OMEGA, <0.0, 0.0, 1.0>, TRUE, 3.0, 1.0,
            REZ_SOUND, "whoosh", 1.0, TRUE,
            REZ_SOUND_COLLIDE, "thud", 0.5,
            REZ_LOCK_AXES, <1.0, 1.0, 0.0>,
            REZ_PARAM_STRING, "hello"
        ]);
        gDerezzed = llDerezObject(gRezzed, DEREZ_DIE) + llDerezObject(gRezzed, DEREZ_MAKE_TEMP) + llDerezObject(gRezzed, DEREZ_TO_INVENTORY);
        gDetails = llGetObjectDetails(gRezzed, [OBJECT_REZZER_KEY]);
    }

    on_rez(integer start)
    {
        gStart = llGetStartString();
    }

    collision_start(integer n)
    {
        gRezzer = llDetectedRezzer(0);
    }
}
