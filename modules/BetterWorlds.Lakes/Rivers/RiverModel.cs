using System;
using System.Collections.Generic;

namespace BetterWorlds.Lakes.Rivers
{
    internal enum RiverKind : byte { River, Stream }

    /// <summary>
    /// One point of a river polyline, after normalisation. <see cref="Width"/> is the full width of the water at its surface, bank to bank (always resolved: a point that
    /// gave none carries the kind's default, and <see cref="HasWidth"/> says whether the author gave one). <see cref="BedY"/> is the absolute Y of the channel floor; NaN
    /// when <see cref="HasBed"/> is false (only a stream can lack one).
    /// </summary>
    internal readonly struct RiverPoint
    {
        public readonly float X, Z, Width, BedY;
        public readonly bool HasWidth, HasBed;

        public RiverPoint(float x, float z, float width, bool hasWidth, float bedY, bool hasBed)
        {
            X = x; Z = z; Width = width; HasWidth = hasWidth; BedY = hasBed ? bedY : float.NaN; HasBed = hasBed;
        }

        public RiverPoint WithXZ(float x, float z) => new RiverPoint(x, z, Width, HasWidth, BedY, HasBed);
        public RiverPoint WithBed(float bedY) => new RiverPoint(X, Z, Width, HasWidth, bedY, true);
        public RiverPoint WithWidth(float width) => new RiverPoint(X, Z, width, true, BedY, HasBed);
    }

    /// <summary>The tunables at the top of rivers.json (WATER-DESIGN 4.1). Every value is clamped when the file is read.</summary>
    internal sealed class RiverSettings
    {
        public float RiverDepth = 3f, RiverWidth = 24f, StreamWidth = 4f, RiverBankRun = 2.5f, StreamBankRun = 2f, StreamDepth = 0.6f;
        public float FallSlope = 1f, MaxCut = 12f, BedShore = 2f;
        public bool ClearBeds = true, MapRivers = true;

        public const float MinRiverDepth = 1f, MaxRiverDepth = 10f, MinRiverWidth = 8f, MaxRiverWidth = 200f, MinStreamWidth = 1f, MaxStreamWidth = 30f;
        public const float MinBankRun = 1f, MaxBankRun = 8f, MinStreamDepth = 0.2f, MaxStreamDepth = 3f, MinFallSlope = 0.3f, MaxFallSlope = 5f;
        public const float MaxMaxCut = 60f, MaxBedShore = 10f;

        public RiverSettings Copy() => (RiverSettings)MemberwiseClone();

        public float WidthOf(RiverKind kind) => kind == RiverKind.River ? RiverWidth : StreamWidth;
        public float DepthOf(RiverKind kind) => kind == RiverKind.River ? RiverDepth : StreamDepth;
        public float BankRunOf(RiverKind kind) => kind == RiverKind.River ? RiverBankRun : StreamBankRun;
    }

    /// <summary>A river or a stream, as authored and normalised. Immutable once a <see cref="RiverSet"/> holds it (the in-game editor works on copies).</summary>
    internal sealed class River
    {
        public string Id = "";
        public string Name = "";
        public RiverKind Kind;
        public string? Source, Mouth;
        public bool Enabled = true;
        /// <summary>Resolved depth: a river's default channel depth below the sea (1..10) or a stream's water depth over its bed (0.2..3).</summary>
        public float Depth;
        public bool HasDepth;
        /// <summary>Resolved clearing past the water (m): a stream's BedShore by default, a river's 0.</summary>
        public float Clear;
        public bool HasClear;
        public RiverPoint[] Points = Array.Empty<RiverPoint>();
        /// <summary>For a river read from a file: the index each kept point had in the file's points list (the reports name points by it). Empty for a river made in code.</summary>
        public int[] SourceIndex = Array.Empty<int>();

        /// <summary>A stream with a point that has no bedY: drawn on the ground, Tarn style, with no groove, no carve and no clearing.</summary>
        public bool NoGroove;
        /// <summary>The polyline's length in metres.</summary>
        public float Length;

        /// <summary>Does the carve touch the ground along this river?</summary>
        public bool Carves => Enabled && !NoGroove && Points.Length >= 2;

        public River Copy()
        {
            var r = (River)MemberwiseClone();
            r.Points = (RiverPoint[])Points.Clone();
            return r;
        }

        public void RecomputeLength()
        {
            double sum = 0;
            for (int i = 1; i < Points.Length; i++)
            {
                double dx = (double)Points[i].X - Points[i - 1].X, dz = (double)Points[i].Z - Points[i - 1].Z;
                sum += Math.Sqrt(dx * dx + dz * dz);
            }
            Length = (float)sum;
        }

        public (string kind, string id)? SourceLink => RiverLinks.Parse(Source);
        public (string kind, string id)? MouthLink => RiverLinks.Parse(Mouth);
    }

    /// <summary>"lake:<id>", "river:<id>", "sea".</summary>
    internal static class RiverLinks
    {
        public static (string kind, string id)? Parse(string? link)
        {
            if (string.IsNullOrEmpty(link)) return null;
            if (link == "sea") return ("sea", "");
            int c = link!.IndexOf(':');
            if (c <= 0 || c == link.Length - 1) return null;
            string kind = link.Substring(0, c), id = link.Substring(c + 1);
            if (kind != "lake" && kind != "river") return null;
            return (kind, id);
        }
    }

    internal enum IssueSeverity : byte { Warning, Error }

    /// <summary>One thing the reader or the validator found. <see cref="Code"/> is stable (the CLI, the Studio and the game use the same codes).</summary>
    internal sealed class RiverIssue
    {
        public IssueSeverity Severity;
        public string Code = "";
        public string River = "";
        public int Point = -1;
        public string Message = "";

        public override string ToString() => (Severity == IssueSeverity.Error ? "error " : "warning ") + Code + (River.Length > 0 ? " [" + River + (Point >= 0 ? "#" + Point : "") + "]" : "") + ": " + Message;
    }

    /// <summary>The result of reading a rivers.json: every issue, in the order the rules are applied.</summary>
    internal sealed class RiverReport
    {
        public readonly List<RiverIssue> Issues = new List<RiverIssue>();
        public int Errors { get; private set; }
        public int Warnings { get; private set; }
        /// <summary>Rivers in the file / rivers kept / points kept.</summary>
        public int RiversInFile, RiversKept, PointsKept;

        public void Add(IssueSeverity severity, string code, string river, int point, string message)
        {
            Issues.Add(new RiverIssue { Severity = severity, Code = code, River = river, Point = point, Message = message });
            if (severity == IssueSeverity.Error) Errors++; else Warnings++;
        }

        public void Error(string code, string river, string message, int point = -1) => Add(IssueSeverity.Error, code, river, point, message);
        public void Warn(string code, string river, string message, int point = -1) => Add(IssueSeverity.Warning, code, river, point, message);

        /// <summary>Adds another report's issues after this one's.</summary>
        public void Append(RiverReport other)
        {
            Issues.AddRange(other.Issues);
            Errors += other.Errors;
            Warnings += other.Warnings;
        }

        public bool Has(string code) { foreach (RiverIssue i in Issues) if (i.Code == code) return true; return false; }

        /// <summary>A one-line summary for the log.</summary>
        public string Summary() => $"{RiversKept} of {RiversInFile} river(s) kept, {PointsKept} point(s), {Errors} error(s), {Warnings} warning(s)";
    }

    /// <summary>The codes of <see cref="RiverIssue.Code"/>.</summary>
    internal static class IssueCodes
    {
        // errors (the river is dropped)
        public const string BadFile = "bad-file", NoId = "no-id", BadId = "bad-id", DupId = "dup-id", BadKind = "bad-kind", FewPoints = "few-points",
            BadCoordinate = "bad-coordinate", TooManyPoints = "too-many-points";
        // warnings (the river is kept)
        public const string Version = "version", DupKey = "dup-key", SettingClamped = "setting-clamped", BadSetting = "bad-setting", LimitRivers = "limit-rivers",
            LimitPoints = "limit-points", DepthClamped = "depth-clamped", ClearClamped = "clear-clamped", BadNumber = "bad-number", OutsideWorld = "outside-world",
            PointsMerged = "points-merged", WidthClamped = "width-clamped", BedClamped = "bed-clamped", BedLevel = "bed-level", NoBed = "no-bed", BadLink = "bad-link",
            UnknownLink = "unknown-link", SharpTurn = "sharp-turn", MouthFar = "mouth-far", SourceFar = "source-far",
            BedAboveGround = "bed-above-ground", MaxCut = "max-cut", Overhang = "overhang", MouthNotSea = "mouth-not-sea", LimitIndex = "limit-index";
    }
}
