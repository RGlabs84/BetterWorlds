// Derived from Better Continents 10 (LGPL-2.1).
// Originally added by Wubarrk on 2026-10-04 for the unifying refactor (0.10.0); adapted for BetterWorlds.

using System;
using System.Linq;
using HarmonyLib;

namespace BetterWorlds.Bakes;

// What the bw_bake console tool needs of the game's console: it answers on the console that asked and in the log. When a dedicated server runs it for an
// admin ("bw_bake server ..."), the admin's console gets the answer too.
internal static class ConsoleTools
{
  // The admin a server runs a remote console command for. ZNet.InternalCommand runs the command for them, so they are known only while it runs
  // (RemoteCallerPatch); a tool takes them when it starts (Output).
  internal static ZRpc? RemoteCaller;

  // The lines of one run of a tool: to the console that asked, while it is there; to the log, unless log is false; and to the admin it runs for.
  internal static Action<string> Output(Terminal? console, bool log = true)
  {
    var caller = RemoteCaller;
    return line =>
    {
      try
      {
        console?.AddString(line);
      }
      catch (Exception)
      {
        // The console that asked is gone.
      }
      if (log)
        BakedLog.Info(line);
      Send(caller, line);
    };
  }

  private static void Send(ZRpc? caller, string line)
  {
    if (caller == null)
      return;
    try
    {
      ZNet.instance?.RemotePrint(caller, line);
    }
    catch (Exception)
    {
      // The admin left.
    }
  }

  // Everything after the command's name, so a path with spaces needs no quotes.
  internal static string Rest(Terminal.ConsoleEventArgs args, string name)
  {
    var line = args.FullLine ?? "";
    return line.Length >= name.Length && line.StartsWith(name, StringComparison.OrdinalIgnoreCase)
      ? line.Substring(name.Length).Trim()
      : string.Join(" ", args.Args.Skip(1)).Trim();
  }
}

// Remembers who sent a remote console command while the server runs it (ConsoleTools.RemoteCaller).
[HarmonyPatch(typeof(ZNet), "InternalCommand")]
internal static class RemoteCallerPatch
{
  private static void Prefix(ZRpc rpc) => ConsoleTools.RemoteCaller = rpc;
  private static void Finalizer() => ConsoleTools.RemoteCaller = null;
}

// Vanilla builds its command table when the terminal first opens; commands made before that are kept, but register again to be sure (the Director's
// pattern for bw_bcupgrade).
[HarmonyPatch(typeof(Terminal), "InitTerminal")]
internal static class RegisterAgainPatch
{
  private static void Postfix()
  {
    BakeCommands.Register();
  }
}

// The commands' own Harmony patches, installed and checked like any other part.
internal sealed class CommandsPart : IBakedPart
{
  public string Name => "commands";

  public void SelfCheck(Action<string> missing)
  {
    if (AccessTools.Method(typeof(ZNet), "InternalCommand") == null)
      missing("ZNet.InternalCommand");
    if (AccessTools.Method(typeof(Terminal), "InitTerminal") == null)
      missing("Terminal.InitTerminal");
    if (AccessTools.Method(typeof(ZNet), "RemoteCommand") == null)
      missing("ZNet.RemoteCommand");
    if (AccessTools.Method(typeof(ZNet), "RemotePrint") == null)
      missing("ZNet.RemotePrint");
    // The sector lists `check` reads (private in the game).
    if (AccessTools.Field(typeof(ZDOMan), "m_objectsBySector") == null)
      missing("ZDOMan.m_objectsBySector");
    if (AccessTools.Field(typeof(ZDOMan), "m_portalObjects") == null)
      missing("ZDOMan.m_portalObjects");
    if (AccessTools.Field(typeof(ZDOMan), "m_objectsByID") == null)
      missing("ZDOMan.m_objectsByID");
  }

  public void Install(Harmony harmony)
  {
    harmony.PatchAll(typeof(RemoteCallerPatch));
    harmony.PatchAll(typeof(RegisterAgainPatch));
  }

  public void WorldBegun(World world)
  {
    BakeRunner.Reset();
  }

  public void WorldLoaded() { }

  public void WorldEnded()
  {
    BakeRunner.Reset();
  }

  public void Frame() { }
}
