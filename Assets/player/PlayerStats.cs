namespace Kursacz.Player
{
    [System.Serializable]
    internal sealed class PlayerStats
    {
        public int jumps;
        public int flashlightCharges;
        public int batterySwaps;
        public int flashlightActivations;
        public int pickups;
        public int drops;
        public int slotChanges;
        public int wrenchSwings;
        public int wrenchHits;
        public double distanceMeters;
        public double walkMeters;
        public double sprintMeters;
        public double playSeconds;
        public double airSeconds;
        public double flashlightSeconds;
        public double chargeUsed;
        public double chargeGained;
    }
}
