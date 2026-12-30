using System.Text.RegularExpressions;

namespace Tactus.Core;

public sealed record EmulatorPreset(string Name, string ExeName);

public static partial class EmulatorPresets
{
    public static IReadOnlyList<EmulatorPreset> All { get; } =
    [
        new("Eden", "eden.exe"),
        new("PCSX2", "pcsx2-qt.exe"),
        new("RPCS3", "rpcs3.exe"),
        new("PPSSPP", "PPSSPPWindows64.exe"),
        new("Dolphin", "Dolphin.exe"),
        new("RetroArch", "retroarch.exe"),
        new("Cemu", "Cemu.exe"),
        new("Ryujinx", "Ryujinx.exe")
    ];

    private static readonly string[] KnownEmulatorPrefixes =
    [
        "eden",
        "pcsx2",
        "rpcs3",
        "ppsspp",
        "dolphin",
        "retroarch",
        "cemu",
        "ryujinx",
        "yuzu",
        "suyu",
        "citra",
        "duckstation",
        "xenia",
        "flycast",
        "melonds",
        "mgba"
    ];

    public static string BuildSafeTitleRegex(string rawWindowTitle, string? emulatorExeName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rawWindowTitle);

        var trimmed = rawWindowTitle.Trim();
        var emulatorStem = ExtractEmulatorStem(emulatorExeName);
        var cleaned = CleanTitle(trimmed, emulatorStem);

        if (string.IsNullOrWhiteSpace(cleaned))
            cleaned = trimmed;

        var escaped = Regex.Escape(cleaned);
        try
        {
            var regex = new Regex(escaped, RegexValidator.RuleOptions, RegexValidator.DefaultTimeout);
            if (regex.IsMatch(rawWindowTitle))
                return escaped;
        }
        catch (ArgumentException)
        {
        }

        return Regex.Escape(trimmed);
    }

    private static string CleanTitle(string rawTitle, string? emulatorStem)
    {
        var candidate = rawTitle;

        if (candidate.Contains('|'))
        {
            var parts = candidate
                .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(p => !IsTelemetryOrEmulatorSegment(p, emulatorStem))
                .ToList();

            if (parts.Count == 1)
                candidate = parts[0];
            else if (parts.Count > 1)
                candidate = parts.OrderByDescending(static p => p.Length).First();
        }

        candidate = StripLeadingEmulatorPrefix(candidate, emulatorStem);
        candidate = StripEdgeTelemetry(candidate);
        return candidate.Trim();
    }

    private static string? ExtractEmulatorStem(string? emulatorExeName)
    {
        if (string.IsNullOrWhiteSpace(emulatorExeName))
            return null;

        var fileName = Path.GetFileNameWithoutExtension(emulatorExeName.Trim());
        if (string.IsNullOrWhiteSpace(fileName))
            return null;

        var dashIndex = fileName.IndexOf('-');
        if (dashIndex > 0)
            fileName = fileName[..dashIndex];

        if (fileName.EndsWith("windows64", StringComparison.OrdinalIgnoreCase))
            fileName = fileName[..^9];
        else if (fileName.EndsWith("windows", StringComparison.OrdinalIgnoreCase))
            fileName = fileName[..^7];

        return fileName.Trim();
    }

    private static bool IsTelemetryOrEmulatorSegment(string segment, string? emulatorStem)
    {
        if (string.IsNullOrWhiteSpace(segment))
            return true;

        var s = segment.Trim();

        if (FpsSegmentRegex().IsMatch(s))
            return true;

        if (BackendOrRuntimeSegmentRegex().IsMatch(s))
            return true;

        if (VersionOnlySegmentRegex().IsMatch(s))
            return true;

        if (StartsWithEmulatorHeader(s, emulatorStem))
            return true;

        return false;
    }

    private static bool StartsWithEmulatorHeader(string text, string? emulatorStem)
    {
        if (!string.IsNullOrWhiteSpace(emulatorStem) && MatchesEmulatorHeaderToken(text, emulatorStem))
            return true;

        foreach (var prefix in KnownEmulatorPrefixes)
        {
            if (MatchesEmulatorHeaderToken(text, prefix))
                return true;
        }

        return false;
    }

    private static bool MatchesEmulatorHeaderToken(string text, string token)
    {
        if (!text.StartsWith(token, StringComparison.OrdinalIgnoreCase))
            return false;

        if (text.Length == token.Length)
            return true;

        var rest = text[token.Length..];
        if (char.IsLetterOrDigit(rest[0]))
            return false;

        var trimmedRest = rest.TrimStart(' ', '-', ':', '/', '_');
        if (trimmedRest.Length == 0)
            return true;

        return char.IsDigit(trimmedRest[0]) ||
               trimmedRest.StartsWith("v", StringComparison.OrdinalIgnoreCase) && trimmedRest.Length > 1 && char.IsDigit(trimmedRest[1]) ||
               trimmedRest.StartsWith("qt", StringComparison.OrdinalIgnoreCase) ||
               trimmedRest.StartsWith("nightly", StringComparison.OrdinalIgnoreCase) ||
               trimmedRest.StartsWith("canary", StringComparison.OrdinalIgnoreCase) ||
               trimmedRest.StartsWith("dev", StringComparison.OrdinalIgnoreCase) ||
               trimmedRest.StartsWith("master", StringComparison.OrdinalIgnoreCase) ||
               trimmedRest.StartsWith("early access", StringComparison.OrdinalIgnoreCase);
    }

    private static string StripLeadingEmulatorPrefix(string text, string? emulatorStem)
    {
        var current = text.Trim();
        for (int i = 0; i < 2; i++)
        {
            var sepIndex = current.IndexOf(" - ", StringComparison.Ordinal);
            if (sepIndex <= 0)
                break;

            var head = current[..sepIndex].Trim();
            var tail = current[(sepIndex + 3)..].Trim();
            if (tail.Length == 0)
                break;

            if (StartsWithEmulatorHeader(head, emulatorStem) || IsTelemetryOrEmulatorSegment(head, emulatorStem))
            {
                current = tail;
                continue;
            }

            break;
        }

        return current;
    }

    private static string StripEdgeTelemetry(string text)
    {
        var current = text.Trim();
        while (true)
        {
            var next = TrailingBracketTelemetryRegex().Replace(current, string.Empty);
            next = TrailingParenTelemetryRegex().Replace(next, string.Empty);
            next = TrailingFpsSuffixRegex().Replace(next, string.Empty);
            next = LeadingBracketTelemetryRegex().Replace(next, string.Empty);
            next = next.Trim(' ', '-', '|');

            if (string.Equals(next, current, StringComparison.Ordinal))
                break;

            current = next;
        }

        return current;
    }

    [GeneratedRegex(@"^(?:fps|vps|speed|frame|ms)\s*[:=]?\s*\d+(?:\.\d+)?(?:\s*%)?$|^\d+(?:\.\d+)?\s*(?:fps|vps|%|ms)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FpsSegmentRegex();

    [GeneratedRegex(@"^(?:vulkan|opengl|gl|d3d\d*|dx\d*|direct3d(?:\s*\d+)?|directx(?:\s*\d+)?|software|metal|null|jit\d*(?:\s+\w+)?|hle|lle|64-bit|32-bit|x64|x86|paused|stopped|compiling\s+shaders.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BackendOrRuntimeSegmentRegex();

    [GeneratedRegex(@"^v?\d+(?:\.\d+)+(?:-[a-z0-9._-]+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionOnlySegmentRegex();

    [GeneratedRegex(@"\s*\[\s*(?:vulkan|opengl|d3d\d*|dx\d*|direct3d|software|metal|fps\s*[:=]?\s*\d+|(?:\d+(?:\.\d+)?\s*fps))[^\]]*\]\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrailingBracketTelemetryRegex();

    [GeneratedRegex(@"^\s*\[\s*(?:vulkan|opengl|d3d\d*|dx\d*|direct3d|software|metal|fps\s*[:=]?\s*\d+|(?:\d+(?:\.\d+)?\s*fps))[^\]]*\]\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LeadingBracketTelemetryRegex();

    [GeneratedRegex(@"\s*\(\s*(?:64-bit|32-bit|vulkan|opengl|d3d\d*|dx\d*|fps\s*[:=]?\s*\d+|\d+(?:\.\d+)?\s*fps)\s*\)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrailingParenTelemetryRegex();

    [GeneratedRegex(@"\s*[-–|]?\s*(?:fps\s*[:=]\s*\d+(?:\.\d+)?|\d+(?:\.\d+)?\s*fps)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrailingFpsSuffixRegex();
}
