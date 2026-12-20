using BepInEx.Configuration;

namespace BetterWorlds.Lakes.Water
{
    /// <summary>
    /// The looks and costs that belong to ONE PLAYER'S machine (BepInEx config, not synced): how far water is built, the per-frame budget, the falls' sheet, mist and sound.
    /// Tarn synced every setting; here what changes the world (depth shading, bed clearing, automatic streams, rivers' settings) is in lakes.json and rivers.json, which travel
    /// with the world, and the knobs below only change how it looks and sounds on one screen.
    /// </summary>
    internal static class WaterSettings
    {
        public static ConfigEntry<float>? BuildRange, BuildBudgetMs, LakeVolume, FallOpacity, FlowSpeed, Mist, Volume, FallLift;

        public static float Range => BuildRange?.Value ?? 400f;
        public static float BudgetMs => BuildBudgetMs?.Value ?? 2f;
        public static float LakeVol => LakeVolume?.Value ?? 0.35f;
        public static float Opacity => FallOpacity?.Value ?? 0.8f;
        public static float Flow => FlowSpeed?.Value ?? 2.5f;
        public static float MistAmount => Mist?.Value ?? 1f;
        public static float FallVolume => Volume?.Value ?? 0.6f;
        public static float Lift => FallLift?.Value ?? 0.35f;

        public static void Bind(ConfigFile cfg)
        {
            BuildRange = cfg.Bind("Water", "BuildRange", 400f, new ConfigDescription("Lakes and stream chunks within this many metres of you are built; they are dropped again 150 m further out.", new AcceptableValueRange<float>(150f, 2000f)));
            BuildBudgetMs = cfg.Bind("Water", "BuildBudgetMs", 2f, new ConfigDescription("Milliseconds per frame spent building lake and stream water.", new AcceptableValueRange<float>(0.5f, 20f)));
            LakeVolume = cfg.Bind("Water", "LakeVolume", 0.35f, new ConfigDescription("Volume of the water sound near a lake (vanilla's ocean loop, quieter). 0 = off.", new AcceptableValueRange<float>(0f, 1f)));
            FallOpacity = cfg.Bind("Falls", "FallOpacity", 0.8f, new ConfigDescription("How solid falling water looks, 0 to 1.", new AcceptableValueRange<float>(0f, 1f)));
            FlowSpeed = cfg.Bind("Falls", "FlowSpeed", 2.5f, new ConfigDescription("How fast falling water seems to move, metres a second (steeper runs faster).", new AcceptableValueRange<float>(0f, 20f)));
            Mist = cfg.Bind("Falls", "Mist", 1f, new ConfigDescription("How much mist rises at the foot of a fall, as a share of the default.", new AcceptableValueRange<float>(0f, 5f)));
            Volume = cfg.Bind("Falls", "Volume", 0.6f, new ConfigDescription("Loudness of a stream and its falls, 0 = silent.", new AcceptableValueRange<float>(0f, 1f)));
            FallLift = cfg.Bind("Falls", "FallLift", 0.35f, new ConfigDescription("How far above the rock falling water is drawn, metres.", new AcceptableValueRange<float>(0f, 3f)));
        }
    }
}
