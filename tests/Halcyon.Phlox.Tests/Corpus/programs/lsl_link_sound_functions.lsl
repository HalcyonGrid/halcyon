// The link sound functions, the sound master and slaves, the limited trigger, the SOUND_* constants and PRIM_COLLISION_SOUND (brief 105 batch S1-1), each used once: the table indexes llLinkPlaySound to llLinkAdjustSoundVolume (590 to 594) and the constants' values are part of the compiled script. The four functions that were in the table already keep their indexes (88 to 90 and 212).
list gList;
integer gInt;

default
{
    state_entry()
    {
        llLinkPlaySound(LINK_SET, "boom", 0.5, SOUND_PLAY);
        llLinkPlaySound(2, "boom", 1.0, SOUND_LOOP | SOUND_SYNC);
        llLinkPlaySound(LINK_THIS, "boom", 1.0, SOUND_TRIGGER);
        llLinkStopSound(LINK_ALL_OTHERS);
        llLinkSetSoundQueueing(LINK_SET, TRUE);
        llLinkSetSoundRadius(LINK_ALL_CHILDREN, 12.5);
        llLinkAdjustSoundVolume(1, 0.25);
        llLoopSoundMaster("boom", 1.0);
        llLoopSoundSlave("boom", 1.0);
        llPlaySoundSlave("boom", 1.0);
        llTriggerSoundLimited("boom", 1.0, <110.0, 120.0, 40.0>, <100.0, 100.0, 30.0>);
        llSetPrimitiveParams([PRIM_COLLISION_SOUND, "boom", 0.4]);
        gList = llGetPrimitiveParams([PRIM_COLLISION_SOUND]);
        gInt = SOUND_PLAY + SOUND_LOOP + SOUND_TRIGGER + SOUND_SYNC;
    }
}
