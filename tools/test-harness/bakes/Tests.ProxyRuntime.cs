// Derived from Better Continents 10 (LGPL-2.1).
// Originally added by Wubarrk on 2026-10-08 for baked placements (0.10.4); adapted for BetterWorlds.Bakes. The tests in this file are new for BetterWorlds (BC10 had no
// such checks); the helpers they stand on (ProxyKit.Fake, ClientKit) are BC10's.
//
// What Bakes-Runtime changed in the shadow proxies, tested without the engine:
//   RtProxyReset          K4: ProxyBook.Reset does not wait for a worker (BC10 slept up to 2 s); it hands a drain routine to ProxyBook.Later
//   RtProxyNoSleep        K4: no Thread.Sleep in the IL of ProxyBook.Reset and BakedMeshShapes.Clear, nor in what they reach (the drain routines)
//   RtProxySettings       the Shadow Proxies, Shadow Proxy Format and Shadow Proxy Near Budget MB settings, and the two environment overrides, reach
//                         ProxyMerge.PlainFormat, the book's NearBudget and the enabled flag (BakedProxy.ReadSettings, which the engine's side runs once a frame)
//   RtProxyLargeWorld     a zone at (1594, 1594): the chunks are relative to the zone, the matrices put them back within a centimetre, the near test is Chebyshev
//   RtProxyReport         the lines BakedProxy.Report says when the proxies are off (the driver's flag, the setting, the environment, blocked) and on
// Nothing here has run in the game. A worker is a real thread here only where the test says so (the ones that park on an event); every other test runs its jobs inline.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using BepInEx.Configuration;
using BetterWorlds.Bakes;
using UnityEngine;
using UnityEngine.Rendering;

namespace BakesHarness;

internal static partial class Tests
{
  private const BindingFlags RtAny = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

  // ---- helpers -------------------------------------------------------------------------------------------------------------------------

  /// <summary>Workers that run a job on a thread of their own once the gate opens: a book's Work delegate that parks its builds.</summary>
  private sealed class RtParking
  {
    public readonly ManualResetEventSlim Gate = new(false);
    /// <summary>Signalled when a worker has started (and is waiting for the gate), and when a job has ended.</summary>
    public readonly CountdownEvent Arrived, Left;
    private readonly List<Thread> threads = [];

    public RtParking(int jobs)
    {
      Arrived = new CountdownEvent(jobs);
      Left = new CountdownEvent(jobs);
    }

    public void Park(Action job)
    {
      var thread = new Thread(() =>
      {
        try { Arrived.Signal(); } catch (InvalidOperationException) { }
        Gate.Wait();
        try { job(); } catch (Exception) { } finally { try { Left.Signal(); } catch (InvalidOperationException) { } }
      }) { IsBackground = true, Name = "proxy test worker" };
      lock (threads)
        threads.Add(thread);
      thread.Start();
    }

    /// <summary>Opens the gate and waits for every worker to end (so that a failing test leaves no thread behind).</summary>
    public bool Release()
    {
      Gate.Set();
      Thread[] all;
      lock (threads)
        all = threads.ToArray();
      return all.All(t => t.Join(10_000));
    }
  }

  private static int RtOrphans(ProxyBook book) => RtKit.Get<System.Collections.ICollection>(book, "orphans").Count;

  private static void RtReadSettings() => typeof(BakedProxy).GetMethod("ReadSettings", RtAny)!.Invoke(null, null);

  private static bool RtSettingEnabled => (bool)RtKit.Field(typeof(BakedProxy), "settingEnabled").GetValue(null);

  private static void RtEnv(string name, string value) => Environment.SetEnvironmentVariable(name, value);

  /// <summary>Takes everything the settings tests change out of the way and puts it back: the BakedSettings entries (static, null in the harness), the two environment
  /// variables, ProxyMerge.PlainFormat, the static book's NearBudget and the private flags of BakedProxy.</summary>
  private static IDisposable RtSaveProxySettings()
  {
    var entries = typeof(BakedSettings).GetFields(RtAny)
      .Where(f => f.FieldType.IsGenericType && f.FieldType.GetGenericTypeDefinition() == typeof(ConfigEntry<>))
      .Select(f => (Field: f, Value: f.GetValue(null))).ToArray();
    foreach (var entry in entries)
      entry.Field.SetValue(null, null);
    string proxies = Environment.GetEnvironmentVariable("BC_SHADOW_PROXIES"), format = Environment.GetEnvironmentVariable("BC_SHADOW_PROXY_FORMAT");
    RtEnv("BC_SHADOW_PROXIES", null);
    RtEnv("BC_SHADOW_PROXY_FORMAT", null);
    bool plain = ProxyMerge.PlainFormat, enabled = BakedProxy.Enabled, setting = RtSettingEnabled;
    bool blocked = (bool)RtKit.Field(typeof(BakedProxy), "blocked").GetValue(null);
    string blockedWhy = (string)RtKit.Field(typeof(BakedProxy), "blockedWhy").GetValue(null);
    float reach = (float)RtKit.Field(typeof(BakedProxy), "lastReach").GetValue(null);
    long budget = BakedProxy.Book.NearBudget;
    return new RtKit.Restore(() =>
    {
      foreach (var entry in entries)
        entry.Field.SetValue(null, entry.Value);
      RtEnv("BC_SHADOW_PROXIES", proxies);
      RtEnv("BC_SHADOW_PROXY_FORMAT", format);
      ProxyMerge.PlainFormat = plain;
      BakedProxy.Enabled = enabled;
      BakedProxy.Book.NearBudget = budget;
      RtKit.SetStatic(typeof(BakedProxy), "settingEnabled", setting);
      RtKit.SetStatic(typeof(BakedProxy), "blocked", blocked);
      RtKit.SetStatic(typeof(BakedProxy), "blockedWhy", blockedWhy);
      RtKit.SetStatic(typeof(BakedProxy), "lastReach", reach);
    });
  }

  private static void RtBindSettings(string file) => BakedSettings.Bind(new ConfigFile(Path.Combine(Work, file), false));

  // ---- K4: Reset does not wait --------------------------------------------------------------------------------------------------------

  private static void RtProxyResetTest()
  {
    Section("proxy runtime (K4): ProxyBook.Reset returns at once and hands the wait for the workers to a routine");
    BakedDraw.ProxyAdopted = BakedDraw.ProxyVersion;
    var kind = ProxyKit.TwoLodKind("wall", ProxyKit.Fan(10), ProxyKit.Triangle());
    BuiltZone Make() => BakedZoneBuild.Build(ClientKit.Zone(0, 0, (0, 5.0, 0.0, 5.0, 0.0, null), (0, 9.0, 0.0, 5.0, 0.0, null)), [kind], 1);
    string why;

    // (a) the plans of both proxies of the camera's zone are parked on workers when the world ends
    var park = new RtParking(2);
    try
    {
      var a = new ProxyKit.Fake();
      a.Book.Work = park.Park;
      var zone = Make();
      a.Book.Tick(ProxyKit.Frame([zone], 1, Vector3.zero));
      C(park.Arrived.Wait(10_000) && a.Book.Building == 2 && RtOrphans(a.Book) == 0 && a.Routines.Count == 0, "two builds are in flight, their workers parked: two slots held, nothing abandoned yet");
      var clock = Stopwatch.StartNew();
      a.Book.Reset();
      long took = clock.ElapsedMilliseconds;
      C(took < 200, $"Reset returned in {took} ms with both workers still in their builds (BC10 waited for them up to 2,000 ms)");
      C(a.Routines.Count == 1, "...and handed one routine to ProxyBook.Later");
      C(RtOrphans(a.Book) == 2 && a.Book.Building == 2 && a.Stores.Count == 0, $"...the two abandoned builds are still pending, their workers hold their slots ({RtOrphans(a.Book)} orphans, {a.Book.Building} slots)");
      C(a.Book.Zones.Count == 0 && zone.Proxy == null && zone.ProxyCover == null, "...and the zone has lost its proxy and its coverage at once");
      C(park.Release() && park.Left.Wait(0), "the workers get out once the gate opens");
      C(a.Book.Building == 0 && RtOrphans(a.Book) == 2, "...they gave their slots back (an abandoned plan is dropped, not run); the builds wait for the routine");
      C(a.RunRoutines() && RtOrphans(a.Book) == 0 && a.Book.Building == 0, "the routine, run to its end, leaves nothing pending: no orphan, no slot held");
      C(a.Stores.Count == 0 && a.NoLeaks(out why), "...and no store was ever made for the abandoned plans");
      a.Book.Tick(ProxyKit.Frame([], 2, Vector3.zero));
      C(a.Book.Building == 0 && a.Book.Retiring == 0 && a.Book.Zones.Count == 0, "the book is empty afterwards: a tick finds nothing to do");
    }
    finally
    {
      park.Release();
    }

    // (b) the writes are parked (the plans ran, the main thread made the stores): the stores must not be released under a worker
    var park2 = new RtParking(2);
    try
    {
      int calls = 0;
      var b = new ProxyKit.Fake();
      b.Book.Work = job =>
      {
        if (Interlocked.Increment(ref calls) <= 2)
          job();
        else
          park2.Park(job);
      };
      var zone = Make();
      b.Book.Tick(ProxyKit.Frame([zone], 1, Vector3.zero));
      C(park2.Arrived.Wait(10_000) && b.Stores.Count == 2 && b.Book.Building == 2 && b.Stores.All(s => s.Releases == 0), "two writes are parked on workers; both stores exist, none released");
      var clock = Stopwatch.StartNew();
      b.Book.Reset();
      long took = clock.ElapsedMilliseconds;
      C(took < 200, $"Reset with two writes in flight returned in {took} ms");
      C(b.Stores.All(s => s.Releases == 0 && !s.Consumed) && RtOrphans(b.Book) == 2 && b.Routines.Count == 1, "...no store was released under a worker; the routine is handed over");
      C(park2.Release() && b.Book.Building == 0 && b.Stores.All(s => s.Releases == 0), "the workers end (an abandoned write writes nothing) and give their slots back; the stores are still the routine's to release");
      C(b.RunRoutines() && b.Stores.All(s => s.Releases == 1 && !s.Consumed) && RtOrphans(b.Book) == 0 && b.NoLeaks(out why), $"the routine releases each store once ({(b.NoLeaks(out why) ? "no leak" : why)})");
    }
    finally
    {
      park2.Release();
    }

    // (c) the default Later runs a routine to its end on the spot (what a book without the engine does)
    int steps = 0;
    bool ended = false;
    System.Collections.IEnumerator Three()
    {
      for (int i = 0; i < 3; i++)
      {
        steps++;
        yield return null;
      }
      ended = true;
    }
    new ProxyBook().Later(Three());
    C(steps == 3 && ended, "the default Later steps a routine to its end");

    // (d) ...so that a book that has the default, Reset with a worker still in, comes back when the worker is out (here a timer opens the gate)
    var park3 = new RtParking(2);
    try
    {
      var book = new ProxyBook
      {
        Work = park3.Park, Settle = _ => true, NewStore = _ => new ByteStore(),
        Upload = (c, _) =>
        {
          c.Store = null;
          return true;
        },
        Free = _ => { }, Draw = (_, _) => { },
      };
      var zone = Make();
      book.Tick(ProxyKit.Frame([zone], 1, Vector3.zero));
      C(park3.Arrived.Wait(10_000) && book.Building == 2, "(again) two builds in flight on a book with the default Later");
      using var opener = new System.Threading.Timer(_ => park3.Gate.Set(), null, 100, Timeout.Infinite);
      var clock = Stopwatch.StartNew();
      book.Reset();
      long took = clock.ElapsedMilliseconds;
      C(RtOrphans(book) == 0 && book.Building == 0 && took < 10_000, $"Reset with the default Later came back once the workers were out ({took} ms), with nothing pending");
    }
    finally
    {
      park3.Release();
    }
  }

  // ---- K4: no sleeping anywhere -------------------------------------------------------------------------------------------------------

  private static readonly Dictionary<short, OpCode> RtOpCodeTable = RtMakeOpCodeTable();

  private static Dictionary<short, OpCode> RtMakeOpCodeTable()
  {
    var table = new Dictionary<short, OpCode>();
    foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
      if (field.GetValue(null) is OpCode op)
        table[op.Value] = op;
    return table;
  }

  /// <summary>The methods a method body calls or makes (call, callvirt, newobj, ldftn, ldvirtftn, jmp), decoded from its IL by hand (MethodBody.GetILAsByteArray and the
  /// opcode table). A token that does not resolve (a reference to an assembly this harness does not load) is counted, not thrown.</summary>
  private static List<MethodBase> RtCalls(MethodBase method, out int unresolved)
  {
    unresolved = 0;
    var calls = new List<MethodBase>();
    byte[] il;
    try
    {
      il = method.GetMethodBody()?.GetILAsByteArray();
    }
    catch (Exception)
    {
      unresolved++;
      return calls;
    }
    if (il == null)
      return calls;
    Type[] typeArgs = method.DeclaringType != null && method.DeclaringType.IsGenericType ? method.DeclaringType.GetGenericArguments() : null;
    Type[] methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null;
    for (int i = 0; i < il.Length;)
    {
      short code = il[i++];
      if (code == 0xFE)
        code = unchecked((short)(0xFE00 | il[i++]));
      var op = RtOpCodeTable[code];
      int size;
      switch (op.OperandType)
      {
        case OperandType.InlineNone:
          size = 0;
          break;
        case OperandType.ShortInlineBrTarget:
        case OperandType.ShortInlineI:
        case OperandType.ShortInlineVar:
          size = 1;
          break;
        case OperandType.InlineVar:
          size = 2;
          break;
        case OperandType.InlineI8:
        case OperandType.InlineR:
          size = 8;
          break;
        case OperandType.InlineSwitch:
          size = 4 + 4 * BitConverter.ToInt32(il, i);
          break;
        default:
          size = 4;
          break;
      }
      if (op.OperandType == OperandType.InlineMethod)
      {
        try
        {
          calls.Add(method.Module.ResolveMethod(BitConverter.ToInt32(il, i), typeArgs, methodArgs));
        }
        catch (Exception)
        {
          unresolved++;
        }
      }
      i += size;
    }
    return calls;
  }

  private static bool RtIsSleep(MethodBase m) => m.Name == "Sleep" && m.DeclaringType?.FullName == "System.Threading.Thread";

  /// <summary>The methods that call Thread.Sleep, among those reached from a root through calls inside one class and the classes nested in it (lambdas, the routines a
  /// compiler makes of a yield): "Class.Method" each. <paramref name="scanned"/> counts the methods read.</summary>
  private static List<string> RtSleepersFrom(MethodBase root, Type scope, out int scanned)
  {
    var seen = new HashSet<MethodBase>();
    var queue = new Queue<MethodBase>();
    var sleepers = new List<string>();
    void Enqueue(MethodBase m)
    {
      if (seen.Add(m))
        queue.Enqueue(m);
    }
    Enqueue(root);
    while (queue.Count > 0 && seen.Count < 5000)
    {
      var method = queue.Dequeue();
      foreach (var callee in RtCalls(method, out _))
      {
        if (RtIsSleep(callee))
        {
          sleepers.Add($"{method.DeclaringType?.Name}.{method.Name}");
          continue;
        }
        var type = callee.DeclaringType;
        if (type == null || (type != scope && type.DeclaringType != scope))
          continue;
        Enqueue(callee);
        if (type != scope)
        {
          // a class made inside the scope: all of it (an iterator's MoveNext is reached through IEnumerator, not by a call)
          foreach (var inner in type.GetMethods(RtAny | BindingFlags.DeclaredOnly))
            Enqueue(inner);
          foreach (var inner in type.GetConstructors(RtAny | BindingFlags.DeclaredOnly))
            Enqueue(inner);
        }
      }
    }
    scanned = seen.Count;
    return sleepers;
  }

  // controls for the scanner: methods of this class that do sleep, never called
  [MethodImpl(MethodImplOptions.NoInlining)]
  private static void RtSleepControl() => Thread.Sleep(1);

  [MethodImpl(MethodImplOptions.NoInlining)]
  private static void RtSleepControlOuter() => RtSleepControl();

  private static void RtProxyNoSleepTest()
  {
    Section("proxy runtime (K4): no Thread.Sleep in ProxyBook.Reset, BakedMeshShapes.Clear, or what they run");
    var reset = typeof(ProxyBook).GetMethod("Reset", RtAny);
    var clear = typeof(BakedMeshShapes).GetMethod("Clear", RtAny);
    C(reset != null && clear != null, "ProxyBook.Reset and BakedMeshShapes.Clear exist");

    // the scanner finds a sleep: directly, and through a call inside the class
    var direct = RtCalls(typeof(Tests).GetMethod("RtSleepControl", RtAny), out _);
    C(direct.Any(RtIsSleep), "(control) the scanner sees Thread.Sleep in a method of this class that calls it");
    var viaControl = RtSleepersFrom(typeof(Tests).GetMethod("RtSleepControlOuter", RtAny), typeof(Tests), out int controlScanned);
    C(viaControl.Count == 1 && controlScanned >= 2, $"(control) ...and one call further in ({string.Join(", ", viaControl)}; {controlScanned} methods read)");

    // the two methods themselves
    foreach (var (name, method, scope) in new[] { ("ProxyBook.Reset", reset, typeof(ProxyBook)), ("BakedMeshShapes.Clear", clear, typeof(BakedMeshShapes)) })
    {
      var calls = RtCalls(method, out int unresolved);
      C(calls.Count > 3 && calls.Any(m => m.Name == "DrainOrphans") && unresolved == 0, $"{name}: its IL was read ({calls.Count} calls: {string.Join(", ", calls.Select(m => m.Name).Distinct().Take(8))}; {unresolved} unresolved)");
      C(!calls.Any(RtIsSleep), $"{name} does not call Thread.Sleep");
      var sleepers = RtSleepersFrom(method, scope, out int scanned);
      C(sleepers.Count == 0 && scanned > 3, $"{name} reaches no Thread.Sleep through the {scanned} methods of {scope.Name} it runs, its drain routine included ({string.Join(", ", sleepers)})");
    }
    // the drain routines are among the methods reached (an iterator class nested in the scope)
    var resetReach = RtSleepersFrom(reset, typeof(ProxyBook), out _);
    C(typeof(ProxyBook).GetNestedTypes(RtAny).Any(t => t.Name.Contains("DrainLater")) && typeof(BakedMeshShapes).GetNestedTypes(RtAny).Any(t => t.Name.Contains("DrainLater")) && resetReach.Count == 0,
      "both drain routines are compiler-made classes inside their owners, which the scan above enters");

    // the sweep: the proxies' types, every method of them, directly
    var asm = typeof(ProxyBook).Assembly;
    Type[] types;
    try
    {
      types = asm.GetTypes();
    }
    catch (ReflectionTypeLoadException e)
    {
      types = e.Types.Where(t => t != null).ToArray();
    }
    string[] proxyTypes = ["ProxyBook", "ProxyBuild", "ProxyVariant", "ZoneProxy", "ProxyMerge", "ProxyRules", "ProxyShape", "ProxyDecode", "ProxyChunk", "ProxyBuilt", "BakedProxy",
      "BakedMeshShapes", "ByteStore", "MeshDataStore", "ChunkStore", "VertexPacker", "VertexLayout", "QuantBox"];
    var sleeping = new List<string>();
    var allSleeping = new List<string>();
    int read = 0;
    foreach (var type in types)
    {
      string top = type.DeclaringType != null ? type.DeclaringType.Name : type.Name;
      foreach (var method in type.GetMethods(RtAny | BindingFlags.DeclaredOnly).Cast<MethodBase>().Concat(type.GetConstructors(RtAny | BindingFlags.DeclaredOnly)))
      {
        read++;
        if (!RtCalls(method, out _).Any(RtIsSleep))
          continue;
        allSleeping.Add($"{type.Name}.{method.Name}");
        if (proxyTypes.Contains(top))
          sleeping.Add($"{type.Name}.{method.Name}");
      }
    }
    C(read > 200 && sleeping.Count == 0, $"no method of the proxies' {proxyTypes.Length} classes (nor their nested ones) calls Thread.Sleep ({string.Join(", ", sleeping)}; {read} methods of the assembly read)");
    System.Console.WriteLine("   Thread.Sleep elsewhere in BetterWorlds.Bakes: " + (allSleeping.Count == 0 ? "nowhere" : string.Join(", ", allSleeping)));
  }

  // ---- the settings reach the proxies --------------------------------------------------------------------------------------------------

  private static void RtProxySettingsTest()
  {
    Section("proxy runtime: the settings and the environment reach ProxyMerge.PlainFormat, the near budget and the enabled flag");
    const long MiB = 1024L * 1024L;
    bool plainBefore = ProxyMerge.PlainFormat;
    string proxiesBefore = Environment.GetEnvironmentVariable("BC_SHADOW_PROXIES"), formatBefore = Environment.GetEnvironmentVariable("BC_SHADOW_PROXY_FORMAT");
    using var saved = RtSaveProxySettings();
    C(BakedProxy.Enabled, "BakedProxy.Enabled starts true (the switches are the setting and the environment; the flag is a test driver's)");

    // no config bound (the offline suite, and the game before the plugin's Awake): the defaults
    C(BakedSettings.ShadowProxiesOn && !BakedSettings.ProxyCompact && BakedSettings.ProxyNearBudgetBytes == 640 * MiB, "with no config bound the helpers say: proxies on, plain, 640 MiB");
    RtReadSettings();
    C(ProxyMerge.PlainFormat && BakedProxy.Book.NearBudget == 640 * MiB && RtSettingEnabled, "...and ReadSettings sets plain, 640 MiB and enabled from them");

    // the defaults of the bound entries
    RtBindSettings("proxy-settings.cfg");
    C(BakedSettings.ShadowProxies!.Value && BakedSettings.ShadowProxyFormat!.Value == BakedProxyFormat.Plain && BakedSettings.ProxyNearBudgetMB!.Value == 0,
      "bound: Shadow Proxies on, Shadow Proxy Format Plain, Shadow Proxy Near Budget MB 0");
    ProxyMerge.PlainFormat = false;
    BakedProxy.Book.NearBudget = 1;
    RtKit.SetStatic(typeof(BakedProxy), "settingEnabled", false);
    RtReadSettings();
    C(ProxyMerge.PlainFormat && BakedProxy.Book.NearBudget == 640 * MiB && RtSettingEnabled, "ReadSettings with the defaults: PlainFormat true, near budget 640 MiB, enabled (each written over a different value first)");

    // Compact: the 12 byte layout, and the budget that goes with it
    BakedSettings.ShadowProxyFormat.Value = BakedProxyFormat.Compact;
    RtReadSettings();
    C(!ProxyMerge.PlainFormat && ProxyMerge.Layout == VertexLayout.Compact && BakedProxy.Book.NearBudget == 320 * MiB, "Shadow Proxy Format Compact: PlainFormat false (ProxyMerge.Layout is the compact one), near budget 320 MiB");

    // an explicit budget wins over the automatic one
    BakedSettings.ProxyNearBudgetMB!.Value = 512;
    RtReadSettings();
    C(!ProxyMerge.PlainFormat && BakedProxy.Book.NearBudget == 512 * MiB, "Shadow Proxy Near Budget MB 512 (still Compact): 512 MiB");
    BakedSettings.ShadowProxyFormat.Value = BakedProxyFormat.Plain;
    RtReadSettings();
    C(ProxyMerge.PlainFormat && ProxyMerge.Layout == VertexLayout.Plain && BakedProxy.Book.NearBudget == 512 * MiB, "...and back to Plain it stays 512 MiB: the setting is read again each frame");
    BakedSettings.ProxyNearBudgetMB.Value = 0;
    RtReadSettings();
    C(BakedProxy.Book.NearBudget == 640 * MiB, "0 again: the automatic 640 MiB for Plain");

    // switched off
    BakedSettings.ShadowProxies.Value = false;
    RtReadSettings();
    C(!RtSettingEnabled && !BakedSettings.ShadowProxiesOn, "Shadow Proxies false: BakedProxy's setting flag is false");
    BakedSettings.ShadowProxies.Value = true;
    RtReadSettings();
    C(RtSettingEnabled, "...and true again: the flag follows");

    // the environment wins over the config
    RtEnv("BC_SHADOW_PROXIES", "0");
    C(!BakedSettings.ShadowProxiesOn, "BC_SHADOW_PROXIES=0 with the setting on: ShadowProxiesOn is false");
    RtReadSettings();
    C(!RtSettingEnabled, "...and ReadSettings sets the flag false");
    RtEnv("BC_SHADOW_PROXIES", "1");
    RtReadSettings();
    C(BakedSettings.ShadowProxiesOn && RtSettingEnabled, "BC_SHADOW_PROXIES=1 leaves the setting its say (on)");
    BakedSettings.ShadowProxies.Value = false;
    RtEnv("BC_SHADOW_PROXIES", null);
    RtReadSettings();
    C(!BakedSettings.ShadowProxiesOn && !RtSettingEnabled, "the variable unset and the setting off: off");
    BakedSettings.ShadowProxies.Value = true;

    RtEnv("BC_SHADOW_PROXY_FORMAT", "compact");
    C(BakedSettings.ProxyCompact, "BC_SHADOW_PROXY_FORMAT=compact with the setting Plain: ProxyCompact is true");
    RtReadSettings();
    C(!ProxyMerge.PlainFormat && BakedProxy.Book.NearBudget == 320 * MiB, "...ReadSettings sets the compact layout and the 320 MiB budget (the budget setting is 0)");
    RtEnv("BC_SHADOW_PROXY_FORMAT", "COMPACT");
    C(BakedSettings.ProxyCompact, "...any case");
    RtEnv("BC_SHADOW_PROXY_FORMAT", "plain");
    RtReadSettings();
    C(!BakedSettings.ProxyCompact && ProxyMerge.PlainFormat, "BC_SHADOW_PROXY_FORMAT=plain leaves the setting its say (Plain)");
    BakedSettings.ShadowProxyFormat.Value = BakedProxyFormat.Compact;
    RtReadSettings();
    C(BakedSettings.ProxyCompact && !ProxyMerge.PlainFormat, "...and with the setting Compact the variable cannot make it Plain");
    RtEnv("BC_SHADOW_PROXY_FORMAT", "compact");
    BakedSettings.ProxyNearBudgetMB.Value = 700;
    RtReadSettings();
    C(!ProxyMerge.PlainFormat && BakedProxy.Book.NearBudget == 700 * MiB, "the variable and a budget of 700: compact, 700 MiB");
    RtEnv("BC_SHADOW_PROXY_FORMAT", null);
    BakedSettings.ShadowProxyFormat.Value = BakedProxyFormat.Plain;
    BakedSettings.ProxyNearBudgetMB.Value = 0;

    // what the settings said is not left behind
    saved.Dispose();
    C(BakedSettings.ShadowProxies == null && BakedSettings.ShadowProxyFormat == null && BakedSettings.ProxyNearBudgetMB == null && BakedSettings.Shadows == null, "the BakedSettings entries are null again (they are static)");
    C(ProxyMerge.PlainFormat == plainBefore && BakedProxy.Enabled && Environment.GetEnvironmentVariable("BC_SHADOW_PROXIES") == proxiesBefore && Environment.GetEnvironmentVariable("BC_SHADOW_PROXY_FORMAT") == formatBefore,
      "ProxyMerge.PlainFormat, BakedProxy.Enabled and the environment are as they were");
  }

  // ---- large worlds -----------------------------------------------------------------------------------------------------------------------

  /// <summary>The largest distance from any of <paramref name="a"/>'s points to the nearest of <paramref name="b"/>'s.</summary>
  private static double RtWorst((double X, double Y, double Z)[] a, (double X, double Y, double Z)[] b)
  {
    double worst = 0;
    foreach (var p in a)
    {
      double best = double.MaxValue;
      foreach (var q in b)
        best = Math.Min(best, Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y) + (p.Z - q.Z) * (p.Z - q.Z)));
      worst = Math.Max(worst, best);
    }
    return worst;
  }

  /// <summary>A chunk's vertices in the world, in double precision, from the numbers in its store and the matrix it is drawn with: what the GPU computes, less its rounding.</summary>
  private static (double X, double Y, double Z)[] RtChunkWorld(ByteStore store, Matrix4x4 m)
  {
    var pos = store.Layout.Find(VertexAttribute.Position).Value;
    var result = new (double X, double Y, double Z)[store.VertexCount];
    for (int v = 0; v < result.Length; v++)
    {
      int at = v * store.Layout.Stride + pos.Offset;
      double x, y, z;
      if (pos.Format == VertexAttributeFormat.Float32)
      {
        x = BitConverter.ToSingle(store.Vertices, at);
        y = BitConverter.ToSingle(store.Vertices, at + 4);
        z = BitConverter.ToSingle(store.Vertices, at + 8);
      }
      else
      {
        x = BitConverter.ToUInt16(store.Vertices, at) / 65535.0;
        y = BitConverter.ToUInt16(store.Vertices, at + 2) / 65535.0;
        z = BitConverter.ToUInt16(store.Vertices, at + 4) / 65535.0;
      }
      result[v] = ((double)m.m00 * x + (double)m.m01 * y + (double)m.m02 * z + m.m03, (double)m.m10 * x + (double)m.m11 * y + (double)m.m12 * z + m.m13,
        (double)m.m20 * x + (double)m.m21 * y + (double)m.m22 * z + m.m23);
    }
    return result;
  }

  private static void RtProxyLargeWorldTest()
  {
    Section("proxy runtime: large worlds (zone 1594, 1594 is 102 km from the origin)");
    const int Big = 1594;
    BakedDraw.ProxyAdopted = BakedDraw.ProxyVersion;
    using var saved = RtSaveProxySettings();
    var shape = ProxyShape.Make([new Vector3(-2f, 0f, -3f), new Vector3(2f, 0f, -3f), new Vector3(0f, 4f, 3f)], null, [0, 1, 2])!;
    var piece = ClientKit.NoLods("post", 1f);
    ProxyKit.Take(piece.Parts[0], shape);
    var kind = ClientKit.Kind("post", piece);
    // 30 pieces at places that are not round numbers, turned every which way, within a zone's half width of its object's place
    var spots = Enumerable.Range(0, 30).Select(i => (Dx: -24.0 + i % 6 * 9.37 + i * 0.0731, Y: i % 5 * 0.7 + 0.123, Dz: -21.0 + i / 6 * 10.11 + i * 0.0517, Yaw: i * 37.3)).ToArray();
    ZoneData Data(int zx, int zz) => ClientKit.Zone(zx, zz, spots.Select(s => (0, zx * 64.0 + s.Dx, s.Y, zz * 64.0 + s.Dz, s.Yaw, (Vector3?)null)).ToArray());
    // each piece's three vertices in the world, in double precision, from the record's quantised numbers
    (double X, double Y, double Z)[] Expected(ZoneData data)
    {
      var list = new List<(double X, double Y, double Z)>();
      for (int k = 0; k < data.Count; k++)
      {
        double px = data.Zone.OriginX + data.X[k] / BakedFormat.UnitsPerMetre, py = data.Y[k] / 1000.0, pz = data.Zone.OriginZ + data.Z[k] / BakedFormat.UnitsPerMetre;
        double yaw = BakedFormat.YawDegrees(data.Yaw[k]) * Math.PI / 180.0, c = Math.Cos(yaw), s = Math.Sin(yaw);
        foreach (var v in shape.Vertices)
          list.Add((px + c * v.x + s * v.z, py + v.y, pz - s * v.x + c * v.z));
      }
      return list.ToArray();
    }
    var bigData = Data(Big, Big);
    var home = Data(0, 0);
    var big = BakedZoneBuild.Build(bigData, [kind], 1);
    var origin = BakedZoneBuild.Build(home, [kind], 1);
    var expected = Expected(bigData);
    float ox = Big * 64f, oz = Big * 64f;

    // the zone object's matrix, and the box of its pieces
    var zp = new ZoneProxy(big, BakedShadows.All);
    var t = zp.ToWorld;
    C(t.m03 == 102_016f && t.m23 == 102_016f && t.m13 == 0f && t.m00 == 1f && t.m11 == 1f && t.m22 == 1f && t.m01 == 0f && t.m02 == 0f && t.m10 == 0f && t.m12 == 0f && t.m20 == 0f && t.m21 == 0f && t.m33 == 1f,
      "the ZoneProxy's matrix is the translation to (102016, 0, 102016) and nothing else");
    double minX = bigData.Count > 0 ? Enumerable.Range(0, bigData.Count).Min(k => bigData.Zone.OriginX + bigData.X[k] / BakedFormat.UnitsPerMetre) : 0;
    double maxZ = Enumerable.Range(0, bigData.Count).Max(k => bigData.Zone.OriginZ + bigData.Z[k] / BakedFormat.UnitsPerMetre);
    C(Math.Abs(zp.Box[0] - (minX - 1.0)) < 0.02 && Math.Abs(zp.Box[5] - (maxZ + 1.0)) < 0.02 && zp.Box[0] > ox - 64f && zp.Box[3] < ox + 64f && zp.Box[2] > oz - 64f && zp.Box[5] < oz + 64f,
      $"the world box of the pieces is around the zone's place, to a centimetre ({zp.Box[0]:0.###} to {zp.Box[3]:0.###} on x, {zp.Box[2]:0.###} to {zp.Box[5]:0.###} on z)");

    // the merge, in both layouts: relative vertices, and the world back from the chunk's matrix
    double worstPlain = 0, worstCompact = 0, worstVsOrigin = 0;
    foreach (var layout in new[] { VertexLayout.Plain, VertexLayout.Compact })
    {
      string name = layout.Quantised ? "compact" : "plain";
      var merged = ProxyMerge.Merge(big, true, BakedShadows.All, ProxyMerge.MaxChunkVertices, layout);
      var atOrigin = ProxyMerge.Merge(origin, true, BakedShadows.All, ProxyMerge.MaxChunkVertices, layout);
      bool small = merged.Chunks.Length > 0 && merged.Chunks.Sum(c => c.VertexCount) == 90;
      foreach (var c in merged.Chunks)
      {
        var (v, _, _) = ProxyKit.Read(c);
        small &= Math.Abs(c.MinX) < 100f && Math.Abs(c.MaxX) < 100f && Math.Abs(c.MinZ) < 100f && Math.Abs(c.MaxZ) < 100f && v.All(p => Math.Abs(p.x) < 100f && Math.Abs(p.z) < 100f);
      }
      C(small, $"{name}: {merged.Chunks.Length} chunk of {merged.Vertices} vertices, every vertex and every chunk box within 100 m of the zone's place on x and z (not 102,000)");
      var world = merged.Chunks.SelectMany(c => RtChunkWorld((ByteStore)c.Store, c.ToWorld(ox, oz))).ToArray();
      double there = RtWorst(world, expected), back = RtWorst(expected, world);
      C(world.Length == expected.Length && Math.Max(there, back) <= 0.01, $"{name}: ToWorld(Zx * 64, Zz * 64) puts the {world.Length} vertices within a centimetre of the double computation (worst {Math.Max(there, back) * 1000:0.0} mm)");
      if (layout.Quantised)
        worstCompact = Math.Max(there, back);
      else
        worstPlain = Math.Max(there, back);
      C(merged.Chunks.All(c => c.ToWorld(ox, oz).m03 == ox + c.Quant.MinX && c.ToWorld(ox, oz).m23 == oz + c.Quant.MinZ && c.ToWorld(ox, oz).m00 == c.Quant.SizeX && c.ToWorld(ox, oz).m22 == c.Quant.SizeZ),
        $"{name}: the chunk is drawn at the zone's place (102016, 102016) plus its box's minimum, scaled by its box");
      C(layout.Quantised || merged.Chunks.All(c => c.Quant.IsUnit && c.ToWorld(ox, oz).m03 == 102_016f && c.ToWorld(ox, oz).m23 == 102_016f), $"{name}: " + (layout.Quantised ? "(compact chunks store fractions of their boxes)" : "a plain chunk's matrix is the translation (102016, 0, 102016)"));
      // against the same zone built at the origin: the same relative vertices, to the float resolution of 102,000 (a centimetre)
      var rel = merged.Chunks.SelectMany(c => ProxyKit.Read(c).Positions.Select(p => ((double)p.x, (double)p.y, (double)p.z))).ToArray();
      var relOrigin = atOrigin.Chunks.SelectMany(c => ProxyKit.Read(c).Positions.Select(p => ((double)p.x, (double)p.y, (double)p.z))).ToArray();
      double drift = Math.Max(RtWorst(rel, relOrigin), RtWorst(relOrigin, rel));
      worstVsOrigin = Math.Max(worstVsOrigin, drift);
      C(rel.Length == relOrigin.Length && drift <= 0.01, $"{name}: the relative vertices equal those of the same zone at the origin to {drift * 1000:0.0} mm");
    }

    // through the book: the matrices Submit draws with
    foreach (bool plain in new[] { false, true })
    {
      ProxyMerge.PlainFormat = plain;
      var zone = BakedZoneBuild.Build(bigData, [kind], 1);
      var fake = new ProxyKit.Fake();
      var stores = new Dictionary<ProxyChunk, ByteStore>();
      fake.Book.Upload = (c, _) =>
      {
        stores[c] = (ByteStore)c.Store;
        ProxyKit.Fake.Consume(c);
        return true;
      };
      var draws = new List<(ProxyChunk Chunk, Matrix4x4 Matrix)>();
      fake.Book.Draw = (c, m) => draws.Add((c, m));
      var camera = new Vector3(102_000f, 0f, 102_000f);
      for (int tick = 0; tick < 6; tick++)
        fake.Book.Tick(ProxyKit.Frame([zone], 1, camera, now: tick));
      BakedDraw.ProxyAdopted = BakedDraw.ProxyVersion;
      fake.Book.Submit(ProxyKit.Frame([zone], 1, camera));
      var world = draws.SelectMany(d => RtChunkWorld(stores[d.Chunk], d.Matrix)).ToArray();
      string name = plain ? "plain" : "compact";
      C(draws.Count > 0 && draws.All(d => d.Chunk.Live) && zone.Proxy != null && zone.Proxy.Cheb == 0, $"{name}: with the camera at (102000, 0, 102000), in the zone, the zone's proxy is drawn ({draws.Count} chunk)");
      double there = RtWorst(world, expected), back = RtWorst(expected, world);
      C(world.Length == expected.Length && Math.Max(there, back) <= 0.01, $"{name}: the matrices the book draws with put the vertices within a centimetre of the double computation (worst {Math.Max(there, back) * 1000:0.0} mm)");
    }

    // the near test, by Chebyshev distance, as at the origin
    (int Dx, int Dz)[] around = [(0, 0), (1, 0), (-1, 1), (1, -1), (1, 1), (2, 0), (0, -2), (2, 2), (-2, 1), (3, 0), (-3, -3)];
    BuiltZone At(int zx, int zz) => BakedZoneBuild.Build(ClientKit.Zone(zx, zz, (0, zx * 64.0 + 5, 0.0, zz * 64.0 + 5, 0.0, null), (0, zx * 64.0 + 9, 0.0, zz * 64.0 + 5, 0.0, null)), [kind], 1);
    string Observe(int zx0, int zz0, Vector3 camera, float reach)
    {
      var zones = around.Select(o => At(zx0 + o.Dx, zz0 + o.Dz)).ToArray();
      var fake = new ProxyKit.Fake();
      for (int tick = 0; tick < 40; tick++)
        fake.Book.Tick(ProxyKit.Frame(zones, 1, camera, reach: reach, now: tick));
      BakedDraw.ProxyAdopted = BakedDraw.ProxyVersion;
      return string.Join(" ", zones.Select(z => z.Proxy == null ? "-" : $"{z.Proxy.Cheb}:{z.Proxy.Near.State}:{z.Proxy.Far.State}:{(fake.Book.Drawn(z.Proxy) is { } d ? (d.Near ? "near" : "far") : "none")}"));
    }
    var farCamera = new Vector3(102_000f, 0f, 102_000f);
    var nearCamera = new Vector3(-16f, 0f, -16f);     // the same place in its zone: 16 m west and south of the zone's centre
    string atFar = Observe(Big, Big, farCamera, 5000f), atNear = Observe(0, 0, nearCamera, 5000f);
    string want = string.Join(" ", around.Select(o =>
    {
      int cheb = Math.Max(Math.Abs(o.Dx), Math.Abs(o.Dz));
      return cheb <= 1 ? $"{cheb}:{ProxyVariant.Ready}:{ProxyVariant.Ready}:near" : $"{cheb}:{ProxyVariant.None}:{ProxyVariant.Ready}:far";
    }));
    C(atFar == want, $"camera at (102000, 0, 102000), reach 5000: a zone within one zone of the camera's (Chebyshev) has the near proxy and draws it, the others have the far one only ({atFar})");
    C(atFar == atNear, "...exactly as at the origin (camera (-16, 0, -16) in zone 0, 0)");
    string reachFar = Observe(Big, Big, farCamera, 100f), reachNear = Observe(0, 0, nearCamera, 100f);
    C(reachFar == reachNear && reachFar != atFar && reachFar.Contains($":{ProxyVariant.Ready}:"), $"with a reach of 100 m the same zones are in reach as at the origin ({reachFar})");

    System.Console.WriteLine($"   large world: worst vertex error {worstPlain * 1000:0.0} mm (plain), {worstCompact * 1000:0.0} mm (compact) against the double computation; the relative vertices drift {worstVsOrigin * 1000:0.0} mm from the origin zone's");
  }

  // ---- BakedProxy.Report ----------------------------------------------------------------------------------------------------------------

  private static List<string> RtReport(int zones = 3)
  {
    var lines = new List<string>();
    BakedProxy.Report(lines.Add, zones);
    return lines;
  }

  private static void RtProxyReportTest()
  {
    Section("proxy runtime: BakedProxy.Report says why the proxies are off, and what they are when on");
    using var saved = RtSaveProxySettings();
    RtBindSettings("proxy-report.cfg");
    RtKit.SetStatic(typeof(BakedProxy), "lastReach", 396f);
    RtReadSettings();

    // on
    var on = RtReport();
    C(on.Count == 6, $"with the proxies on there are six lines: the numbers, the kinds, the cost, the reach and the settings, two for the parts ({on.Count})");
    C(on.Count > 0 && on[0].StartsWith("Shadow proxies: 0 of 3 ring zones have one"), "the first line is the book's numbers, for the ring given");
    C(on.Count > 1 && on[1].StartsWith("Shadow proxy memory by kind") && on[1].Contains("none yet"), "...the second the kinds' memory (none yet)");
    C(on.Count > 2 && on[2].StartsWith("Shadow proxy cost:"), "...the third the cost");
    C(on.Count > 3 && on[3].Contains("Shadow proxies reach 396 m") && on[3].Contains("plain: 24 bytes (the Shadow Proxy Format setting)") && on[3].Contains("near budget 640 MB") && on[3].Contains("material not made yet"),
      $"...the fourth the reach, the plain layout, the 640 MB budget and that no material is made ({(on.Count > 3 ? on[3] : "")})");
    C(on.Skip(4).All(l => l.StartsWith("Shadow proxy parts of") || l.StartsWith("Shadow proxy shapes:")), "...and the last two the parts' fates and the shapes read");

    // the settings show in the reach line
    BakedSettings.ShadowProxyFormat!.Value = BakedProxyFormat.Compact;
    RtReadSettings();
    var compact = RtReport();
    C(compact.Count == 6 && compact[3].Contains("compact: 12 bytes (the Shadow Proxy Format setting, or BC_SHADOW_PROXY_FORMAT=compact)") && compact[3].Contains("near budget 320 MB"), $"Format Compact: the reach line says compact, 12 bytes, 320 MB ({(compact.Count > 3 ? compact[3] : "")})");
    BakedSettings.ProxyNearBudgetMB!.Value = 512;
    RtReadSettings();
    C(RtReport()[3].Contains("near budget 512 MB"), "...and a budget of 512 says 512 MB");
    BakedSettings.ShadowProxyFormat.Value = BakedProxyFormat.Plain;
    BakedSettings.ProxyNearBudgetMB.Value = 0;
    RtReadSettings();

    // no reach, or Shadows Off
    RtKit.SetStatic(typeof(BakedProxy), "lastReach", 0f);
    var noReach = RtReport();
    C(noReach.Count == 1 && noReach[0].Contains("none yet, or the game has shadows off"), $"no reach yet (or a game with shadows off): one line saying so ({string.Join(" | ", noReach)})");
    RtKit.SetStatic(typeof(BakedProxy), "lastReach", 396f);
    BakedSettings.Shadows!.Value = BakedShadows.Off;
    var shadowsOff = RtReport();
    C(shadowsOff.Count == 1 && shadowsOff[0].Contains("the Shadows setting is Off"), $"the Shadows setting Off: one line saying so ({string.Join(" | ", shadowsOff)})");
    BakedSettings.Shadows.Value = BakedShadows.All;

    // switched off by the driver's flag
    BakedProxy.Enabled = false;
    var driver = RtReport();
    C(driver.Count == 1 && driver[0].StartsWith("Shadow proxies: switched off") && driver[0].Contains("every piece casts its own shadows"), $"BakedProxy.Enabled false (a test driver's): one line, switched off ({string.Join(" | ", driver)})");
    System.Console.WriteLine("   (Report) the driver's flag says: " + string.Join(" | ", driver));
    BakedProxy.Enabled = true;

    // switched off by the setting
    BakedSettings.ShadowProxies!.Value = false;
    RtReadSettings();
    var bySetting = RtReport();
    C(bySetting.Count == 1 && bySetting[0].StartsWith("Shadow proxies: switched off") && bySetting[0].Contains("the Shadow Proxies setting") && bySetting[0].Contains("every piece casts its own shadows"),
      $"the Shadow Proxies setting off: one line, switched off, naming the setting ({string.Join(" | ", bySetting)})");
    System.Console.WriteLine("   (Report) the setting says: " + string.Join(" | ", bySetting));

    // switched off by the environment (the setting on)
    BakedSettings.ShadowProxies.Value = true;
    RtEnv("BC_SHADOW_PROXIES", "0");
    RtReadSettings();
    var byEnv = RtReport();
    C(byEnv.Count == 1 && byEnv[0].StartsWith("Shadow proxies: switched off") && byEnv[0].Contains("every piece casts its own shadows"), $"BC_SHADOW_PROXIES=0 with the setting on: one line, switched off ({string.Join(" | ", byEnv)})");
    C(byEnv.Count == 1 && byEnv[0].Contains("BC_SHADOW_PROXIES"), "...and the line names the environment variable that did it (the user set no setting)");
    System.Console.WriteLine("   (Report) the environment says: " + string.Join(" | ", byEnv));
    RtEnv("BC_SHADOW_PROXIES", null);
    RtReadSettings();
    C(RtSettingEnabled && RtReport().Count == 6, "the variable gone, the line goes with it");

    // the driver's flag is asked first, then the setting
    BakedProxy.Enabled = false;
    BakedSettings.ShadowProxies.Value = false;
    RtReadSettings();
    var both = RtReport();
    C(both.Count == 1 && both[0] == driver[0], "with the driver's flag and the setting both off the flag's line comes");
    BakedProxy.Enabled = true;
    BakedSettings.ShadowProxies.Value = true;
    RtReadSettings();

    // blocked: no material, or a proxy that cannot be drawn (BakedProxy.Block, which the material and the draw call)
    var block = typeof(BakedProxy).GetMethod("Block", RtAny)!;
    var logged = LogHandler.During(() => block.Invoke(null, ["no opaque piece material with a shadow caster pass"]));
    C(logged.Any(l => l.Contains("shadow proxies are off: no opaque piece material with a shadow caster pass; the pieces cast their own shadows")), $"Block warns once in the log ({string.Join(" | ", logged)})");
    var blocked = RtReport();
    C(blocked.Count == 1 && blocked[0] == "Shadow proxies: off, no opaque piece material with a shadow caster pass; every piece casts its own shadows.", $"blocked: one line with the reason ({string.Join(" | ", blocked)})");
    BakedSettings.ShadowProxies.Value = false;
    RtReadSettings();
    C(RtReport()[0].StartsWith("Shadow proxies: switched off"), "blocked and switched off by the setting: the setting's line comes first");
    BakedSettings.ShadowProxies.Value = true;
    RtReadSettings();
    BakedProxy.Enabled = false;
    C(RtReport()[0].StartsWith("Shadow proxies: switched off"), "blocked and the driver's flag off: the flag's line comes first");
    BakedProxy.Enabled = true;
    RtKit.SetStatic(typeof(BakedProxy), "blocked", false);
    RtKit.SetStatic(typeof(BakedProxy), "blockedWhy", "");
    C(RtReport().Count == 6, "unblocked: the full report again");
  }
}
