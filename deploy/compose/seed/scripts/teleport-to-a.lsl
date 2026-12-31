// The teleporter pad of Region B: touch it and the viewer shows the world map at Region A's landing point.
// Checked by hand in a viewer: teleport. The map's Teleport button does the rest.

default
{
    touch_start(integer total_number)
    {
        llMapDestination("Test Region A", <128.0, 128.0, 26.0>, ZERO_VECTOR);
    }
}
