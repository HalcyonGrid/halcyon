// The volume-detect box of the walk field (region B): solid to nothing, but it tells what enters and leaves it.
// Checked by hand in a viewer: avatars against objects, phantoms and volumes.

default
{
    state_entry()
    {
        llVolumeDetect(TRUE);
    }

    collision_start(integer total_number)
    {
        integer i;
        for (i = 0; i < total_number; ++i)
            llSay(0, llDetectedName(i) + " went in");
    }

    collision_end(integer total_number)
    {
        integer i;
        for (i = 0; i < total_number; ++i)
            llSay(0, llDetectedName(i) + " came out");
    }
}
