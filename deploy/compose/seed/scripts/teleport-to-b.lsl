// The teleporter pad of Region A: touch it and the viewer shows the world map at Region B's landing point.
// Checked by hand in a viewer: teleport. The map's Teleport button does the rest.

default
{
    touch_start(integer total_number)
    {
        llMapDestination("Test Region B", <24.0, 128.0, 26.0>, ZERO_VECTOR);
    }
}
