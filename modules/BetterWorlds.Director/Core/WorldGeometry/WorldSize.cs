// Portions derived from Better Continents (BetterContinents.WorldSizePatch.cs and Patcher.cs, LGPL-2.1, by Wubarrk): the groups of patches that follow a world's size.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using HarmonyLib;

namespace BetterWorlds.Director.Core;

/// <summary>
/// The size of the world being played, and the patches that make the game follow it. Valheim writes its 10000 m world and 500 m edge into the code
/// as constants (the ship's push back, the kill zone, the water's edge, the wind, the terrain formulas), and places everything else by the distance
/// from the centre. <see cref="Apply"/> switches the groups of patches that rewrite those constants to the size of the world being loaded; modules
/// only read <see cref="Current"/> and may subscribe to <see cref="Changed"/>.
///
/// The groups, in the order <see cref="Apply"/> switches them (<see cref="OrderSectors"/> .. <see cref="OrderMinimap"/>):
/// sectors first, because the save's ZDOs are filed into the sector array and it must have its final shape before the first one is; then the edge
/// (the ship's push back, the kill zone, the water's edge, the wind, the base and biome heights' edge); then the Ashlands' limit (and the size
/// Expand World Data is told); then the layout (the alt-biome grid, the locations, the game's own biome bands, rings, lakes and rivers); then the
/// minimap, which follows the layout. Every group is off for the vanilla size: it unpatches, and a vanilla world runs the game's own code byte for byte.
/// </summary>
public static class WorldSize
{
    /// <summary>Order of the sector array and save chunks group (<c>WorldSectors</c>): before anything files a ZDO.</summary>
    public const int OrderSectors = 100;
    /// <summary>Order of the edge group (<see cref="EdgePatches.Edge"/>).</summary>
    public const int OrderEdge = 200;
    /// <summary>Order of the Ashlands' limit group (<see cref="EdgePatches.AshlandsLimit"/>), which also tells Expand World Data the size.</summary>
    public const int OrderAshlandsLimit = 300;
    /// <summary>Order of the layout group (alt-biome grid, locations, biome bands, rings, lakes).</summary>
    public const int OrderLayout = 400;
    /// <summary>Order of the minimap group, which follows the layout.</summary>
    public const int OrderMinimap = 500;

    /// <summary>The one Harmony id of every geometry group (edge, Ashlands' limit, layout, sectors, minimap). Never <c>UnpatchAll</c> it: groups unpatch their own methods.</summary>
    public const string HarmonyId = "com.wubarrk.betterworlds.geometry";

    private static volatile WorldGeometry current = WorldGeometry.Vanilla;

    /// <summary>
    /// The size of the world being played (vanilla's at the main menu and for the menu world). One volatile read and no allocation, so a worker thread
    /// may read it in a tight loop; take it once into a local per call, for it can be swapped (it is immutable). It is published after the patches
    /// switched, by <see cref="Apply"/>.
    /// </summary>
    public static WorldGeometry Current => current;

    /// <summary>Raised on the main thread after <see cref="Apply"/> switched the patch groups and published a different size.</summary>
    public static event Action<WorldGeometry>? Changed;

    /// <summary><c>vanillaMetres * Current.LayoutRatio</c>: a distance the game places by the world's size, at this world's scale.</summary>
    public static float Scale(float vanillaMetres) => (float)(vanillaMetres * current.LayoutRatio);

    /// <summary>Expand World Size (<c>expand_world_size</c>) is installed. It sizes and lays out the world itself, so the layout group stays off (and <see cref="Current"/> says the layout is not scaled).</summary>
    public static bool ExpandWorldSizeInstalled => ExpandWorldCompat.ExpandWorldSizeInstalled;

    /// <summary>Expand World Data (<c>expand_world_data</c>) is installed. It is told the world's size, and its location data is in fractions of the radius, so the locations are not scaled again.</summary>
    public static bool ExpandWorldDataInstalled => ExpandWorldCompat.ExpandWorldDataInstalled;

    // ---- the Harmony instance ---------------------------------------------------------------------------------------------

    private static Harmony? harmony;

    /// <summary>The Harmony instance every geometry group patches with (<see cref="HarmonyId"/>).</summary>
    internal static Harmony Harmony => harmony ??= new Harmony(HarmonyId);

    // ---- the registry -----------------------------------------------------------------------------------------------------

    private static readonly object registryLock = new();
    private static readonly List<IWorldSizeGroup> groups = new();
    private static bool builtInsRegistered;
    private static bool discovered;

    /// <summary>
    /// Plugs a group of patches into <see cref="Apply"/>. Idempotent (the same instance, or another with the same name, is ignored). Groups are
    /// switched in <see cref="IWorldSizeGroup.Order"/>. A group in the Director's assembly is also found without this call: see
    /// <see cref="IWorldSizeGroup"/> and <see cref="WorldSizeGroupHostAttribute"/>.
    /// </summary>
    internal static void RegisterGroup(IWorldSizeGroup group)
    {
        if (group == null)
            throw new ArgumentNullException(nameof(group));
        lock (registryLock)
        {
            foreach (var known in groups)
            {
                if (ReferenceEquals(known, group))
                    return;
                if (string.Equals(known.Name, group.Name, StringComparison.OrdinalIgnoreCase))
                {
                    Log.Warn($"World size: a group named '{group.Name}' is already registered ({known.GetType().Name}); {group.GetType().Name} is ignored.");
                    return;
                }
            }
            groups.Add(group);
            // A stable order: by Order, then by when it was registered.
            var ordered = groups.Select((g, i) => (g, i)).OrderBy(x => x.g.Order).ThenBy(x => x.i).Select(x => x.g).ToList();
            groups.Clear();
            groups.AddRange(ordered);
        }
    }

    /// <summary>The registered groups, in the order <see cref="Apply"/> switches them.</summary>
    internal static IReadOnlyList<IWorldSizeGroup> Groups
    {
        get
        {
            EnsureGroups();
            lock (registryLock)
                return groups.ToArray();
        }
    }

    private static void EnsureGroups()
    {
        bool registerBuiltIns, discover;
        lock (registryLock)
        {
            registerBuiltIns = !builtInsRegistered;
            discover = !discovered;
            builtInsRegistered = true;
            discovered = true;
        }
        if (registerBuiltIns)
        {
            RegisterGroup(EdgePatches.Edge);
            RegisterGroup(EdgePatches.AshlandsLimit);
        }
        if (discover)
            DiscoverGroups();
    }

    // The groups other files of this assembly declare: a class implementing IWorldSizeGroup with a constructor that takes nothing, and the static
    // IWorldSizeGroup fields and properties of a class marked WorldSizeGroupHost.
    private static void DiscoverGroups()
    {
        Type[] types;
        try
        {
            types = typeof(WorldSize).Assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types.Where(t => t != null).ToArray()!;
        }
        catch (Exception ex)
        {
            Log.Warn($"World size: could not look for groups of patches: {ex.Message}");
            return;
        }
        foreach (var type in types)
        {
            try
            {
                // A static class is abstract and sealed to reflection: only a host may be one.
                if (type.IsInterface || type.IsGenericTypeDefinition)
                    continue;
                if (!type.IsAbstract && typeof(IWorldSizeGroup).IsAssignableFrom(type))
                {
                    var ctor = type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                    if (ctor != null)
                        RegisterGroup((IWorldSizeGroup)ctor.Invoke(null));
                }
                if (type.IsDefined(typeof(WorldSizeGroupHostAttribute), false))
                {
                    RuntimeHelpers.RunClassConstructor(type.TypeHandle);
                    const BindingFlags statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                    foreach (var field in type.GetFields(statics))
                        if (typeof(IWorldSizeGroup).IsAssignableFrom(field.FieldType) && field.GetValue(null) is IWorldSizeGroup fromField)
                            RegisterGroup(fromField);
                    foreach (var property in type.GetProperties(statics))
                        if (property.GetIndexParameters().Length == 0 && typeof(IWorldSizeGroup).IsAssignableFrom(property.PropertyType)
                            && property.GetValue(null, null) is IWorldSizeGroup fromProperty)
                            RegisterGroup(fromProperty);
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"World size: could not register the group(s) of {type.Name}: {(ex.InnerException ?? ex).Message}");
            }
        }
    }

    // ---- Apply ------------------------------------------------------------------------------------------------------------

    private static readonly object applyLock = new();
    private static bool applying;
    private static (WorldGeometry g, string reason)? pending;
    private static string lastSummary = "";
    private static bool precisionNoted;

    /// <summary>The line the last <see cref="Apply"/> that switched something logged (for the Utilities tab and the tests).</summary>
    internal static string LastSummary => lastSummary;

    /// <summary>
    /// Main thread. Switches the patch groups (sectors, edge, Ashlands' limit, layout, minimap) to <paramref name="g"/> in their order, then publishes
    /// <see cref="Current"/> and raises <see cref="Changed"/>. Idempotent and safe to call in any order: a group only does something when its size
    /// changes, vanilla unpatches everything (a vanilla world runs the game's own code byte for byte), and one line is logged when anything switched.
    /// A group that throws is logged and the others are still switched. Call it before the world generates or files a ZDO (the Director does).
    /// </summary>
    /// <param name="g">The size, as read from the world's world.json (null is vanilla).</param>
    /// <param name="reason">Why, for the log ("world.json", "main menu").</param>
    public static void Apply(WorldGeometry g, string reason)
    {
        lock (applyLock)
        {
            if (applying)
            {
                // From a Changed handler or a group: after the switch in progress, with the last request standing.
                pending = (g ?? WorldGeometry.Vanilla, reason);
                return;
            }
            applying = true;
            try
            {
                var next = (g: g ?? WorldGeometry.Vanilla, reason);
                for (int turn = 0; ; turn++)
                {
                    ApplyOnce(next.g, next.reason);
                    if (pending is not { } more || turn >= 8)
                        break;
                    next = more;
                    pending = null;
                }
            }
            finally
            {
                applying = false;
                pending = null;
            }
        }
    }

    private static void ApplyOnce(WorldGeometry requested, string reason)
    {
        EnsureGroups();
        // Expand World Size lays the world out itself: the layout is not scaled here, whatever world.json says, so nothing reads a ratio that no patch applies.
        var g = ExpandWorldCompat.ExpandWorldSizeInstalled && requested.ScaledLayout && !requested.IsVanilla ? requested.WithScaledLayout(false) : requested;
        if (!ReferenceEquals(g, requested))
            ExpandWorldCompat.NoteLayoutLeftToExpandWorldSize(requested);
        var previous = current;

        IWorldSizeGroup[] ordered;
        lock (registryLock)
            ordered = groups.ToArray();

        bool switched = false;
        var parts = new List<string>(ordered.Length);
        foreach (var group in ordered)
        {
            bool changed;
            try
            {
                changed = group.Update(Harmony, g);
            }
            catch (Exception ex)
            {
                ReportGroupProblem($"the '{group.Name}' group could not switch to {g}: {Log.Text(ex.InnerException ?? ex)}");
                parts.Add($"{group.Name} FAILED");
                continue;
            }
            switched |= changed;
            parts.Add(Describe(group, changed));
        }

        // The patches have switched: publish, then tell.
        current = g;
        bool sizeChanged = !g.SameAs(previous);
        if (switched || sizeChanged)
        {
            var summary = new StringBuilder("World size: ").Append(g.IsVanilla && g.ScaledLayout ? "vanilla, " : "").Append(g);
            summary.Append(" (").Append(reason).Append("): ").Append(string.Join(", ", parts)).Append('.');
            int problemCount = Problems.Count;
            if (problemCount > 0)
                summary.Append(' ').Append(problemCount).Append(problemCount == 1 ? " problem" : " problems").Append(" so far (errors above).");
            lastSummary = summary.ToString();
            Log.Info(lastSummary);
            if (g.TotalRadius > 65000f && !precisionNoted)
            {
                // Once: A3.4. A float has 24 bits; at 100 km its step is 7.8 mm (not yet tested in game).
                precisionNoted = true;
                Log.Info("World size: this world reaches past 65 km, where a float position is only precise to about 8 mm at the far edge (movement, physics and terrain seams may show it; not yet tested in game).");
            }
            ExpandWorldCompat.LogDecisionOnce(g);
        }
        if (sizeChanged)
            RaiseChanged(g);
    }

    private static string Describe(IWorldSizeGroup group, bool changed)
    {
        if (group is IWorldSizeGroupInfo info)
        {
            var text = new StringBuilder(group.Name).Append(info.Active ? " on" : " off");
            if (!string.IsNullOrEmpty(info.Detail))
                text.Append(" (").Append(info.Detail).Append(')');
            else if (changed)
                text.Append(" (switched)");
            return text.ToString();
        }
        return group.Name + (changed ? " switched" : " unchanged");
    }

    private static void RaiseChanged(WorldGeometry g)
    {
        var handlers = Changed;
        if (handlers == null)
            return;
        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((Action<WorldGeometry>)handler)(g);
            }
            catch (Exception ex)
            {
                Log.Error($"World size: a Changed handler ({handler.Method.DeclaringType?.Name}.{handler.Method.Name}) threw: {Log.Text(ex)}");
            }
        }
    }

    // ---- what went wrong --------------------------------------------------------------------------------------------------

    private static readonly List<string> problems = new();

    /// <summary>What could not be patched or switched since the game started (a constant not where it was expected, a method not in this game, a group that threw). Empty when all is well.</summary>
    internal static IReadOnlyList<string> Problems
    {
        get
        {
            lock (problems)
                return problems.ToArray();
        }
    }

    // True when this is the first time the text is recorded.
    private static bool RecordProblem(string text)
    {
        lock (problems)
        {
            if (problems.Count >= 200 || problems.Contains(text))
                return false;
            problems.Add(text);
            return true;
        }
    }

    /// <summary>A group could not switch or a part could not be patched: logged as an error and kept in <see cref="Problems"/>.</summary>
    internal static void ReportGroupProblem(string text)
    {
        // Harmony runs a method's transpilers again whenever anyone patches it: the same failure is said once.
        if (RecordProblem(text))
            Log.Error("World size: " + text);
    }

    /// <summary>
    /// A transpiler (<see cref="IlConstants.Edit"/>) could not find a constant it replaces: logged as an error naming the method and kept in
    /// <see cref="Problems"/> (a warning when Expand World Size is installed, which moves the same constants and may have been first).
    /// </summary>
    internal static void ReportPatchProblem(string method, Exception ex)
    {
        var message = (ex.InnerException ?? ex).Message;
        if (!RecordProblem($"{method}: {message}"))
            return;
        if (ExpandWorldCompat.ExpandWorldSizeInstalled)
            Log.Warn($"World size: {method} was not patched: {message} Expand World Size is installed and moves the same constants; whichever patch runs first wins, so keep its World radius and edge equal to world.json's.");
        else
            Log.Error($"World size: {method} was NOT patched for this world's size ({message}) That method keeps the game's own numbers; the game version may have changed it.");
    }

    // ---- the tests ----------------------------------------------------------------------------------------------------------

    /// <summary>For the offline tests: drops every registered group (not unpatched: call Apply(Vanilla) first), the discovery and the built-ins, and publishes vanilla's size.</summary>
    internal static void ResetForTests(bool builtIns, bool discover)
    {
        lock (registryLock)
        {
            groups.Clear();
            builtInsRegistered = !builtIns;
            discovered = !discover;
        }
        lock (problems)
            problems.Clear();
        current = WorldGeometry.Vanilla;
        lastSummary = "";
        precisionNoted = false;
        applying = false;
        pending = null;
        Changed = null;
    }

    // ---- the log ----------------------------------------------------------------------------------------------------------

    /// <summary>Where the geometry code writes. The tests set <see cref="Sink"/>; in the game it is the Director's log.</summary>
    internal static class Log
    {
        /// <summary>(level: 0 info, 1 warning, 2 error; text). Null: the Director's BepInEx log.</summary>
        internal static Action<int, string>? Sink;

        /// <summary>An exception as text; never throws (building a stack trace can itself fail when an assembly is missing).</summary>
        internal static string Text(Exception ex)
        {
            try
            {
                return ex.ToString();
            }
            catch (Exception)
            {
                return ex.GetType().Name + ": " + ex.Message;
            }
        }

        internal static void Info(string text) => Write(0, text);
        internal static void Warn(string text) => Write(1, text);
        internal static void Error(string text) => Write(2, text);

        private static void Write(int level, string text)
        {
            var sink = Sink;
            if (sink != null)
            {
                sink(level, text);
                return;
            }
            var log = BetterWorldsDirector.Log;
            if (log == null)
                return;
            text = "[BetterWorlds] " + text;
            if (level == 0) log.LogInfo(text);
            else if (level == 1) log.LogWarning(text);
            else log.LogError(text);
        }
    }
}

/// <summary>
/// A group of patches (or other changes) that follows the size of the world. <see cref="WorldSize.Apply"/> calls <see cref="Update"/> on every
/// registered group, in <see cref="Order"/>, whenever it is asked for a size. Register one with <see cref="WorldSize.RegisterGroup"/>, or declare it
/// where it is found by itself: a class implementing this interface with a constructor that takes nothing (any visibility) is created and registered
/// on the first <see cref="WorldSize.Apply"/>, and so is every static field or property of a class marked <see cref="WorldSizeGroupHostAttribute"/>
/// whose type implements it.
/// </summary>
internal interface IWorldSizeGroup
{
    /// <summary>Short and unique ("sectors", "edge", "layout"): the log line names it.</summary>
    string Name { get; }

    /// <summary>When the group is switched: <see cref="WorldSize.OrderSectors"/>, <see cref="WorldSize.OrderEdge"/>, <see cref="WorldSize.OrderAshlandsLimit"/>, <see cref="WorldSize.OrderLayout"/> or <see cref="WorldSize.OrderMinimap"/> (or a number between).</summary>
    int Order { get; }

    /// <summary>
    /// Switch to <paramref name="g"/>: off (unpatched) for the vanilla size, on for any other, and patched again when the size changes. Main thread.
    /// Idempotent: the same size again does nothing. Returns true when it switched something. May throw (it is logged and the other groups still switch).
    /// <paramref name="g"/> is the effective size: the layout of <paramref name="g"/> is already "not scaled" (ratio 1) when Expand World Size lays the world out.
    /// </summary>
    bool Update(Harmony harmony, WorldGeometry g);
}

/// <summary>Optional: a group that can say whether it is on, for the log line (<see cref="PatchGroup"/> does).</summary>
internal interface IWorldSizeGroupInfo : IWorldSizeGroup
{
    /// <summary>Patched for a size that is not vanilla's.</summary>
    bool Active { get; }

    /// <summary>A few words for the log ("8/8 parts"), or empty.</summary>
    string Detail { get; }
}

/// <summary>Marks a static class whose static <see cref="IWorldSizeGroup"/> fields and properties <see cref="WorldSize"/> registers by itself on the first <see cref="WorldSize.Apply"/>.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
internal sealed class WorldSizeGroupHostAttribute : Attribute
{
}

/// <summary>A game method and the patches of one class on it, switched together by a <see cref="PatchGroup"/>.</summary>
internal sealed class PatchPart
{
    private readonly Func<MethodBase?> target;
    private readonly Type host;
    private readonly string? prefix, postfix, transpiler;

    /// <param name="target">The game's method (looked up when patching, so a method that is not in this game fails that part and no other).</param>
    /// <param name="host">The class that declares the patch methods, static, of any visibility.</param>
    /// <param name="prefix">Name of the prefix in <paramref name="host"/>, or null.</param>
    /// <param name="postfix">Name of the postfix, or null.</param>
    /// <param name="transpiler">Name of the transpiler, or null.</param>
    public PatchPart(Func<MethodBase?> target, Type host, string? prefix = null, string? postfix = null, string? transpiler = null)
    {
        this.target = target;
        this.host = host;
        this.prefix = prefix;
        this.postfix = postfix;
        this.transpiler = transpiler;
    }

    // For the offline tests only: Harmony cannot apply a patch on the machines they run on (MonoMod's native helper does not load), so a test
    // replaces the two calls that reach it. (target, prefix, postfix, transpiler) and (target, patch method). Null in the game.
    internal static Action<MethodBase, MethodInfo?, MethodInfo?, MethodInfo?>? PatchHook;
    internal static Action<MethodBase, MethodInfo>? UnpatchHook;

    private MethodInfo? Info(string? name) =>
        name == null ? null : AccessTools.Method(host, name) ?? throw new MissingMethodException(host.Name, name);

    /// <summary>What Harmony.Patch does, through the processor: the call that is the same in BepInEx's HarmonyX and in Lib.Harmony.</summary>
    public void Patch(Harmony harmony)
    {
        var method = target() ?? throw new MissingMethodException("the method " + this + " is not in this game");
        var before = Info(prefix);
        var after = Info(postfix);
        var rewrite = Info(transpiler);
        var hook = PatchHook;
        if (hook != null)
        {
            hook(method, before, after, rewrite);
            return;
        }
        var processor = harmony.CreateProcessor(method);
        if (before != null)
            processor.AddPrefix(new HarmonyMethod(before));
        if (after != null)
            processor.AddPostfix(new HarmonyMethod(after));
        if (rewrite != null)
            processor.AddTranspiler(new HarmonyMethod(rewrite));
        processor.Patch();
    }

    /// <summary>Removes this part's patch methods from the game's method, and only those: another owner's patches on it stay.</summary>
    public void Unpatch(Harmony harmony)
    {
        var method = target();
        if (method == null)
            return;
        foreach (var name in new[] { prefix, postfix, transpiler })
        {
            var patch = Info(name);
            if (patch == null)
                continue;
            var hook = UnpatchHook;
            if (hook != null)
                hook(method, patch);
            else
                harmony.Unpatch(method, patch);
        }
    }

    /// <summary>For the log: the game's method.</summary>
    public override string ToString()
    {
        try
        {
            return target() is { } method ? $"{method.DeclaringType?.Name}.{method.Name}" : "(a method not in this game)";
        }
        catch (Exception ex)
        {
            return $"(a method not found: {ex.Message})";
        }
    }
}

/// <summary>
/// Patches that are on for any size but vanilla's, and read the size they were patched for. The group remembers that size (<see cref="Size"/>) and its
/// transpilers read it: Harmony runs all of a method's transpilers again whenever any patch of that method changes, ours or another mod's, so every run
/// must find the size of its own group. A group is patched again when its size changes, so the edge always follows the world being loaded, the way it
/// does for the first world loaded.
/// </summary>
internal sealed class PatchGroup : IWorldSizeGroupInfo
{
    private readonly PatchPart[] parts;
    private readonly Func<WorldGeometry, WorldGeometry> effective;
    private readonly Action<PatchGroup>? switched;
    private readonly Func<WorldGeometry, object?>? variant;
    private volatile WorldGeometry size = WorldGeometry.Vanilla;
    private volatile WorldGeometry asked = WorldGeometry.Vanilla;
    private object? patchedVariant;
    private volatile bool patched;
    private int failedParts;

    /// <param name="name">See <see cref="IWorldSizeGroup.Name"/>.</param>
    /// <param name="order">See <see cref="IWorldSizeGroup.Order"/>.</param>
    /// <param name="parts">The game's methods this group patches.</param>
    /// <param name="effective">The size this group follows for a world's size (null: the world's own). The layout group passes vanilla's for a world whose layout is not scaled.</param>
    /// <param name="switched">Called after every switch (on, off or again), on the main thread: for what is not a patch (the water already in the scene).</param>
    /// <param name="variant">
    /// Null for every group but one whose parts do not all follow one size (the edge group with only part of Better Continents' "no edge"): what else its transpilers read, compared with
    /// <see cref="object.Equals(object, object)"/>. The group is patched again when it changes, even for the same <paramref name="effective"/> size. Null (the usual answer) changes nothing.
    /// </param>
    public PatchGroup(string name, int order, PatchPart[] parts, Func<WorldGeometry, WorldGeometry>? effective = null, Action<PatchGroup>? switched = null,
                      Func<WorldGeometry, object?>? variant = null)
    {
        Name = name;
        Order = order;
        this.parts = parts;
        this.effective = effective ?? (g => g);
        this.switched = switched;
        this.variant = variant;
    }

    public string Name { get; }
    public int Order { get; }

    /// <summary>The size the group is patched for; vanilla's while it is off.</summary>
    public WorldGeometry Size => size;

    /// <summary>The world's own size the group was last switched (or assumed) for, before <c>effective</c>: what a part that keeps the world's size reads while the group holds another one.</summary>
    public WorldGeometry Asked => asked;

    public bool Patched => patched;
    public bool Active => patched;

    public string Detail => patched ? $"{parts.Length - failedParts}/{parts.Length} parts" : "";

    /// <summary>The parts the last switch could not patch (also in <see cref="WorldSize.Problems"/>).</summary>
    public int FailedParts => failedParts;

    /// <summary>Off for vanilla's size, on for any other, and patched again when the size changes. False when nothing changed. A part that cannot be patched (another mod changed the method first) is logged, and the others are still patched.</summary>
    public bool Update(Harmony harmony, WorldGeometry g)
    {
        var target = effective(g);
        object? v = variant?.Invoke(g);
        if (!Changes(target) && Equals(v, patchedVariant))
            return false;
        bool unpatch = patched;
        asked = g;
        patchedVariant = v;
        size = target;
        patched = !target.IsVanilla;
        failedParts = 0;
        if (unpatch)
            foreach (var part in parts)
                Try(part, "unpatch", () => part.Unpatch(harmony));
        if (patched)
            foreach (var part in parts)
                if (!Try(part, "patch", () => part.Patch(harmony)))
                    failedParts++;
        if (switched != null)
        {
            try
            {
                switched(this);
            }
            catch (Exception ex)
            {
                WorldSize.Log.Error($"World size: after switching the '{Name}' group: {WorldSize.Log.Text(ex)}");
            }
        }
        return true;
    }

    /// <summary>Whether <see cref="Update"/> would switch the group for this world's size: on or off, or the size it is patched for.</summary>
    public bool WouldChange(WorldGeometry g) => Changes(effective(g)) || !Equals(variant?.Invoke(g), patchedVariant);

    private bool Changes(WorldGeometry target) => target.IsVanilla ? patched : !patched || !target.SameAs(size);

    private bool Try(PatchPart part, string what, Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex)
        {
            // Harmony wraps what went wrong (its "IL Compile Error" says nothing): the innermost exception is the cause.
            var cause = ex.GetBaseException();
            WorldSize.ReportGroupProblem($"the '{Name}' group could not {what} {part}: {cause.GetType().Name}: {cause.Message}");
            return false;
        }
    }

    /// <summary>For the offline tests: the group as patched for this size, without Harmony.</summary>
    internal void Assume(WorldGeometry g)
    {
        asked = g;
        size = effective(g);
        patchedVariant = variant?.Invoke(g);
        patched = !size.IsVanilla;
    }
}
