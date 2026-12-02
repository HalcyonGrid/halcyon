// The giver box of the Compose test grid's world: on touch it gives the toucher the notecard and the object it holds.
// Checklist lines: give, and task inventory (docs/viewer-validation.md).

default
{
    touch_start(integer total_number)
    {
        key toucher = llDetectedKey(0);
        llGiveInventory(toucher, "Test notecard");
        llGiveInventory(toucher, "Test cube");
        llSay(0, "Given: the notecard and the cube.");
    }
}
