// Written for BetterWorlds (BAKE-DESIGN 3.5). Better Continents 10 ran its coroutines on its plugin object; the runtime half of the bake layer has a host of its own.

using System;
using System.Collections;
using UnityEngine;

namespace BetterWorlds.Bakes;

// A hidden object that runs the coroutines of the runtime half (the reconciliation, the terrain refresh after a new ground, the late freeing of a
// zone's meshes). It does not belong to the plugin: nothing that stops the plugin's own coroutines (a world's end) stops these, and `StopAll` ends them
// exactly when the world they were started for does. Created on the first use, on the main thread.
internal sealed class BakedRuntimeHost : MonoBehaviour
{
  private static BakedRuntimeHost? instance;

  /// <summary>Starts a coroutine. (A field, for the offline tests, which have no engine to run one: they step the enumerator themselves.)</summary>
  internal static Func<IEnumerator, object?> Runner = StartOnHost;

  internal static object? Start(IEnumerator routine) => Runner(routine);

  private static object? StartOnHost(IEnumerator routine)
  {
    if (instance == null)
    {
      var go = new GameObject("BetterBakes runtime") { hideFlags = HideFlags.HideAndDontSave };
      DontDestroyOnLoad(go);
      instance = go.AddComponent<BakedRuntimeHost>();
    }
    return instance.StartCoroutine(routine);
  }

  /// <summary>Ends every coroutine started here (a world ends).</summary>
  internal static void StopAll()
  {
    if (instance != null)
      instance.StopAllCoroutines();
  }

  private void OnDestroy()
  {
    if (instance == this)
      instance = null;
  }
}
