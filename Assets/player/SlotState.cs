using System;

namespace Kursacz.Player
{
    [Serializable]
    public sealed class SlotState
    {
        public int revision;
        public int selected;
        public string[] slots;
        public float flashlight;
        public float[] batteries;

        public SlotState(PlayerCarry carry)
        {
            revision = carry.Revision;
            selected = carry.Selected;
            slots = new string[PlayerCarry.Capacity];
            flashlight = carry.LightCharge;
            batteries = new float[PlayerCarry.Capacity];
            for (int i = 0; i < slots.Length; i++)
            {
                slots[i] = carry.SlotName(i);
                batteries[i] = carry.BatteryCharge(i);
            }
        }
    }
}
