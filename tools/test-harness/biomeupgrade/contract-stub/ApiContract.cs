// The API surface of BiomeUpgrade as BetterWorlds' host adapter uses it (BiomeUpgrade DESIGN.md section 4; src/Game/Api.cs of 2026-11-24). A STAND-IN for the offline tests: see the csproj.
using System;
using System.Collections.Generic;
using BiomeUpgrade.Core;

namespace BiomeUpgrade.Game
{
    public readonly struct RelabelContext
    {
        public readonly float RealX, RealZ, BaseAltitude;
        public readonly Heightmap.Biome Current;
        public RelabelContext(float realX, float realZ, float baseAltitude, Heightmap.Biome current)
        { RealX = realX; RealZ = realZ; BaseAltitude = baseAltitude; Current = current; }
    }

    public delegate bool RelabelInside(in RelabelContext c);

    public interface IUpgradeHost
    {
        string Name { get; }
        bool Owns(World world);
        UpgradeState LoadState(World world);
        void SaveState(World world, UpgradeState s);
        bool CoversPoint(float realX, float realZ);
        float RealWorldRadius { get; }
        void BackupWorld(World world, string label);
    }

    public static class Api
    {
        /// <summary>Test hooks: what the stand-in answers.</summary>
        public static readonly List<IUpgradeHost> Hosts = new List<IUpgradeHost>();
        public static Func<float, float, bool, bool> LegacyHook = (x, z, pre) => true;
        public static UpgradeState CurrentState;

        public static void RegisterHost(IUpgradeHost host) { Hosts.Add(host); }
        public static void RegisterRelabel(string ewdBiomeName, RelabelInside inside, float minBaseAltitude = float.NegativeInfinity) { }
        public static bool IsLegacy(float x, float z, bool preGeneration) => LegacyHook(x, z, preGeneration);
        public static bool Applies(float x, float z, bool preGeneration) => !IsLegacy(x, z, preGeneration);
        public static float CoordinateScale => 1f;
        public static float RealWorldRadius => 10000f;
        public static WorldMode Mode => CurrentState == null ? WorldMode.Off : CurrentState.Mode;
        public static UpgradeState State => CurrentState;
#pragma warning disable 0067
        public static event Action<UpgradeState> StateChanged;
#pragma warning restore 0067
    }
}
