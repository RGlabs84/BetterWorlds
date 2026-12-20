namespace BetterWorlds.Lakes
{
    /// <summary>The bits of a float (BitConverter.SingleToInt32Bits is not in .NET Framework 4.8, the game's runtime). Used for keys and fingerprints only.</summary>
    internal static class FloatBits
    {
        public static unsafe int Of(float value) => *(int*)&value;
    }
}
