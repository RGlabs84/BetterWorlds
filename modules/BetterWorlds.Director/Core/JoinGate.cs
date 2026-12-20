using System;
using System.Collections.Generic;

namespace BetterWorlds.Director.Core;

/// <summary>What the gate needs to know about the server: the facts vanilla's RPC_PeerInfo checks, as plain values and delegates (the offline tests supply their own).</summary>
internal sealed class GateEnv
{
    public Func<string, string, bool> IsAllowed = (host, name) => true;
    /// <summary>Players in the world right now (vanilla's GetNrOfPlayers).</summary>
    public Func<int> PlayerCount = () => 0;
    /// <summary>Joins that are held at this moment (their PeerInfo has not run yet): they take a place and a UID as much as a connected player does.</summary>
    public int HeldCount;
    public ISet<long> HeldUids = new HashSet<long>();
    public Func<long, bool> IsConnected = uid => false;
    /// <summary>The server's password hash (vanilla's m_serverPassword; empty = none).</summary>
    public string ServerPassword = "";
    /// <summary>Is this invite secret one the platform accepts (vanilla: MatchmakingProvider.SecretKeyOk).</summary>
    public Func<string, bool> SecretKeyOk = secret => false;
    public string HostName = "";
    /// <summary>
    /// The game's network version, or null when it cannot be read (the check is then left to vanilla). Read LIVE from the loaded game assembly (<see cref="JoinGate.LiveNetworkVersion"/>): writing
    /// <c>Version.c_networkVersion</c> here would make the compiler copy the value of the assembly this DLL was built against into it, and every other game build would fail every join.
    /// </summary>
    public uint? NetworkVersion = JoinGate.LiveNetworkVersion;
    public int MaxPlayers = 10;
}

/// <summary>
/// The held PeerInfo is read before the checks of vanilla's <c>RPC_PeerInfo</c> run, so the same checks are made first, here: a player who vanilla would refuse
/// gets nothing sent (no profile, no 512 MB of maps). Anything unreadable counts as refused (vanilla then decides). Deliberately NOT repeated: the Steam session
/// ticket - a second BeginAuthSession for the same ticket breaks the real one. The caps of the transfer (bytes per join, one join per address, a deadline) cover that.
/// </summary>
internal static class JoinGate
{
    /// <summary>
    /// <c>Version.c_networkVersion</c> of the game that is running, from the metadata of its assembly (GetRawConstantValue reads the loaded assembly, not this one). A C# <c>const</c> is copied
    /// into the code that uses it at compile time, so a plain use would stay at the value of the game build BetterWorlds was compiled against (40 for 1.0.17; 1.0.20 has 41).
    /// </summary>
    internal static readonly uint? LiveNetworkVersion = ReadNetworkVersion();

    private static uint? ReadNetworkVersion()
    {
        try
        {
            var field = typeof(global::Version).GetField("c_networkVersion", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            return field?.GetRawConstantValue() is uint v ? v : (uint?)null;
        }
        catch
        {
            return null;
        }
    }

    internal static bool Check(ZPackage original, GateEnv env, out long uid, out string reason)
    {
        uid = 0;
        reason = "";
        try
        {
            var p = new ZPackage(original.GetArray());
            uid = p.ReadLong();
            string versionString = p.ReadString();
            // vanilla: a client older than FirstVersionWithNetworkVersion sends no network version, which counts as 0 and fails
            uint networkVersion = 0;
            if (GameVersion.TryParseGameVersion(versionString, out GameVersion gv) && gv >= global::Version.FirstVersionWithNetworkVersion)
                networkVersion = p.ReadUInt();
            if (env.NetworkVersion is uint expected && networkVersion != expected) { reason = "incompatible network version"; return false; }
            p.ReadVector3();
            string name = p.ReadString();
            p.ReadString();                                             // PlayFab id
            SimulationDistance.Deserialize(ref p);
            string passwordHash = p.ReadString();
            string inviteSecret = p.ReadString();

            if (!env.IsAllowed(env.HostName, name)) { reason = "banned or not on the permitted list"; return false; }
            if (env.PlayerCount() + env.HeldCount >= env.MaxPlayers) { reason = "server full"; return false; }
            if (env.IsConnected(uid) || env.HeldUids.Contains(uid)) { reason = "already connected"; return false; }
            // vanilla: a wrong password passes only with an invite secret the platform accepts - a made-up secret does not
            bool passwordOk = env.ServerPassword == passwordHash;
            bool secretOk = !string.IsNullOrEmpty(inviteSecret) && env.SecretKeyOk(inviteSecret);
            if (!passwordOk && !secretOk) { reason = "wrong password"; return false; }
            return true;
        }
        catch (Exception ex)
        {
            reason = "unreadable PeerInfo (" + ex.Message + ")";
            return false;
        }
    }
}
