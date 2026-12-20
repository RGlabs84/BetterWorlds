// Written for BetterWorlds (BAKE-DESIGN 3.13 D9): the client manager's four calls into the layer's paint, found by name.

using System;
using System.Reflection;

namespace BetterWorlds.Bakes;

// The layer's paint (1 m cells of dirt, pavement and cultivation written into the terrain's base mask so that grass stops on streets) is a file of its own,
// Paint/BakedPaint.cs, which the roads design owns and may rewrite whole. The manager (BakedClient) only has to tell it four things and ask it one:
//
//   Changed(next, changed)    a new layer is current (the zones whose paint may differ)
//   Tick(layer, reference)    once a frame: read the paint of the zones near the reference zone
//   Offer(zone, cells, rev)   a zone was decoded and has these paint cells
//   Clear()                   a world ends
//   ZonesPainted              for `stats`
//
// This class finds those members of BakedPaint by name, once, and calls them; whatever of them BakedPaint does not have is a call that does nothing. So the
// manager compiles and runs whether Paint/BakedPaint.cs is a port of Better Continents 10's, the roads design's own, or not there yet.
internal static class BakedPaintLink
{
  private const BindingFlags Any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

  private static bool bound;
  private static Action<BakedLayer?, ZoneKey[]?>? changed;
  private static Action<BakedLayer?, ZoneKey>? tick;
  private static Action<ZoneKey, byte[]?, uint>? offer;
  private static Action? clear;
  private static Func<int>? painted;

  /// <summary>Whether BakedPaint was found at all.</summary>
  internal static bool Linked { get { Bind(); return changed != null || tick != null || offer != null || clear != null || painted != null; } }

  internal static void Changed(BakedLayer? next, ZoneKey[]? zones)
  {
    Bind();
    changed?.Invoke(next, zones);
  }

  internal static void Tick(BakedLayer? layer, ZoneKey reference)
  {
    Bind();
    tick?.Invoke(layer, reference);
  }

  internal static void Offer(ZoneKey zone, byte[]? cells, uint revision)
  {
    Bind();
    offer?.Invoke(zone, cells, revision);
  }

  internal static void Clear()
  {
    Bind();
    clear?.Invoke();
  }

  internal static int ZonesPainted
  {
    get
    {
      Bind();
      return painted?.Invoke() ?? 0;
    }
  }

  private static void Bind()
  {
    if (bound)
      return;
    bound = true;
    try
    {
      var type = typeof(BakedLayer).Assembly.GetType("BetterWorlds.Bakes.BakedPaint");
      if (type == null)
        return;
      changed = Make<Action<BakedLayer?, ZoneKey[]?>>(type, "Changed");
      tick = Make<Action<BakedLayer?, ZoneKey>>(type, "Tick");
      offer = Make<Action<ZoneKey, byte[]?, uint>>(type, "Offer");
      clear = Make<Action>(type, "Clear");
      var property = type.GetProperty("ZonesPainted", Any);
      if (property?.GetGetMethod(true) is { } getter)
        painted = (Func<int>?)TryDelegate(typeof(Func<int>), getter);
    }
    catch (Exception e)
    {
      BakedLog.Warn("Baked placements: the layer's paint could not be linked (" + e.GetBaseException().Message + "); the manager goes on without it.");
    }
  }

  private static T? Make<T>(Type type, string name) where T : Delegate
  {
    var invoke = typeof(T).GetMethod("Invoke")!;
    var wanted = Array.ConvertAll(invoke.GetParameters(), p => p.ParameterType);
    var method = type.GetMethod(name, Any, null, wanted, null);
    return method == null ? null : (T?)TryDelegate(typeof(T), method);
  }

  private static Delegate? TryDelegate(Type delegateType, MethodInfo method)
  {
    try
    {
      return Delegate.CreateDelegate(delegateType, method);
    }
    catch (ArgumentException)
    {
      return null;
    }
  }
}
