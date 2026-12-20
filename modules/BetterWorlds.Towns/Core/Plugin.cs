using BepInEx.Logging;
using UnityEngine;

namespace BetterWorlds.Towns.Core;

/// <summary>Logger and coroutine host shared by the Towns classes.</summary>
internal static class Plugin
{
    internal static ManualLogSource? Log;
    internal static MonoBehaviour? Host;
}
