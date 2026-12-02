// Particles, link messages and prim parameters, with long constant lists.
integer gOn;

particles(integer on)
{
    if (!on) { llParticleSystem([]); return; }
    llParticleSystem([
        PSYS_PART_FLAGS, PSYS_PART_EMISSIVE_MASK | PSYS_PART_INTERP_COLOR_MASK | PSYS_PART_INTERP_SCALE_MASK | PSYS_PART_FOLLOW_VELOCITY_MASK,
        PSYS_SRC_PATTERN, PSYS_SRC_PATTERN_EXPLODE,
        PSYS_PART_START_COLOR, <1.0, 0.8, 0.2>,
        PSYS_PART_END_COLOR, <1.0, 0.1, 0.0>,
        PSYS_PART_START_ALPHA, 1.0,
        PSYS_PART_END_ALPHA, 0.0,
        PSYS_PART_START_SCALE, <0.2, 0.2, 0.0>,
        PSYS_PART_END_SCALE, <0.8, 0.8, 0.0>,
        PSYS_PART_MAX_AGE, 2.5,
        PSYS_SRC_BURST_RATE, 0.05,
        PSYS_SRC_BURST_PART_COUNT, 8,
        PSYS_SRC_BURST_SPEED_MIN, 0.5,
        PSYS_SRC_BURST_SPEED_MAX, 1.5,
        PSYS_SRC_ACCEL, <0.0, 0.0, -0.3>,
        PSYS_SRC_OMEGA, ZERO_VECTOR
    ]);
}

setColor(integer link, vector color, float alpha)
{
    llSetLinkPrimitiveParamsFast(link, [PRIM_COLOR, ALL_SIDES, color, alpha, PRIM_GLOW, ALL_SIDES, alpha * 0.2,
        PRIM_FULLBRIGHT, ALL_SIDES, alpha > 0.5]);
}

default
{
    state_entry()
    {
        gOn = FALSE;
        particles(gOn);
        integer i;
        for (i = 2; i <= llGetNumberOfPrims(); ++i)
            setColor(i, <(float)i / 10, 0.5, 1.0 - (float)i / 10>, 1.0);
    }

    touch_start(integer n)
    {
        gOn = !gOn;
        particles(gOn);
        llMessageLinked(LINK_SET, gOn, "toggle", llDetectedKey(0));
    }

    link_message(integer sender, integer num, string str, key id)
    {
        if (str == "color")
        {
            list p = llCSV2List((string)id);
            setColor(sender, <llList2Float(p, 0), llList2Float(p, 1), llList2Float(p, 2)>, (float)num / 100);
        }
        else if (str == "reset") llResetScript();
    }

    changed(integer c)
    {
        if (c & CHANGED_LINK) llResetScript();
    }
}
