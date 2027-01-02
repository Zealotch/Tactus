using System.Diagnostics;
using System.IO.Enumeration;
using System.Security;

namespace Tactus.Core;

/// <summary>
/// Fast, strictly read-only, time- and entry-bounded screenshot counter for live session-end notifications.
/// Performs zero database writes and zero per-file <see cref="FileInfo"/> syscalls by reading timestamps
/// directly from Win32 <c>WIN32_FIND_DATA</c> via <see cref="FileSystemEnumerator{TResult}"/>.
/// </summary>
public static class SessionScreenshotCounter
{
    public const int DefaultMaxDurationMs = 150;
    public const int DefaultMaxEntries = 20_000;
    public const int DefaultMaxDepth = 4;

    public static int CountSessionScreenshotsBounded(
        IReadOnlyList<string>? watchFolders,
        DateTimeOffset sessionStartedUtc,
        DateTimeOffset sessionEndedUtc,
        string? gameName = null,
        string? exeName = null,
        int maxDurationMs = DefaultMaxDurationMs,
        int maxEntries = DefaultMaxEntries,
        int maxDepth = DefaultMaxDepth)
    {
        _ = gameName;
        _ = exeName;

        if (watchFolders is null ||
            watchFolders.Count == 0 ||
            maxDurationMs <= 0 ||
            maxEntries <= 0 ||
            maxDepth < 0)
        {
            return 0;
        }

        var startedUtc = sessionStartedUtc.ToUniversalTime();
        var endedUtc = sessionEndedUtc.ToUniversalTime();
        var effectiveEndUtc = endedUtc >= startedUtc ? endedUtc : startedUtc;

        var windowStart = startedUtc - ScreenshotMatcherService.PreSessionTolerance;
        var windowEnd = effectiveEndUtc + ScreenshotMatcherService.PostSessionTolerance;

        var state = new ScanState(
            windowStart,
            windowEnd,
            maxDurationMs,
            maxEntries,
            maxDepth);

        for (int i = 0; i < watchFolders.Count; i++)
        {
            var rawFolder = watchFolders[i];
            if (string.IsNullOrWhiteSpace(rawFolder))
                continue;

            string fullRoot;
            try
            {
                fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawFolder.Trim()));
                if (!Directory.Exists(fullRoot))
                    continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PathTooLongException or DirectoryNotFoundException or ArgumentException or NotSupportedException or SecurityException)
            {
                continue;
            }

            if (state.VisitedDirs.Add(fullRoot))
                state.Stack.Push((fullRoot, 0));
        }

        if (state.Stack.Count == 0)
            return 0;

        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        };

        while (state.Stack.Count > 0)
        {
            if (state.Aborted || state.Clock.ElapsedMilliseconds >= state.MaxDurationMs)
                return 0;

            var (currentDir, depth) = state.Stack.Pop();

            try
            {
                using var enumerator = new BoundedDirectoryScanner(currentDir, depth, options, state);
                while (enumerator.MoveNext())
                {
                    if (state.Aborted)
                        return 0;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PathTooLongException or DirectoryNotFoundException or ArgumentException or NotSupportedException or SecurityException)
            {
                continue;
            }

            if (state.Aborted || state.Clock.ElapsedMilliseconds >= state.MaxDurationMs)
                return 0;
        }

        return state.Aborted ? 0 : state.MatchedCount;
    }

    private static bool IsSupportedImageExtension(ReadOnlySpan<char> extension)
    {
        return extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".webp", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSkippedDirectoryName(ReadOnlySpan<char> name)
    {
        return name.IsEmpty
            || name.Equals("thumbnails", StringComparison.OrdinalIgnoreCase)
            || name.Equals(".git", StringComparison.OrdinalIgnoreCase)
            || name.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase)
            || name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class ScanState(
        DateTimeOffset windowStart,
        DateTimeOffset windowEnd,
        int maxDurationMs,
        int maxEntries,
        int maxDepth)
    {
        public Stopwatch Clock { get; } = Stopwatch.StartNew();
        public DateTimeOffset WindowStart { get; } = windowStart;
        public DateTimeOffset WindowEnd { get; } = windowEnd;
        public int MaxDurationMs { get; } = maxDurationMs;
        public int MaxEntries { get; } = maxEntries;
        public int MaxDepth { get; } = maxDepth;
        public Stack<(string Dir, int Depth)> Stack { get; } = new();
        public HashSet<string> VisitedDirs { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int EntriesVisited { get; set; }
        public int MatchedCount { get; set; }
        public bool Aborted { get; set; }
    }

    private sealed class BoundedDirectoryScanner(
        string directory,
        int currentDepth,
        EnumerationOptions options,
        ScanState state)
        : FileSystemEnumerator<byte>(directory, options)
    {
        protected override bool ContinueOnError(int error) => true;

        protected override byte TransformEntry(ref FileSystemEntry entry) => 1;

        protected override bool ShouldIncludeEntry(ref FileSystemEntry entry)
        {
            if (state.Aborted)
                return true;

            int visited = ++state.EntriesVisited;
            if (visited > state.MaxEntries || ((visited & 63) == 0 && state.Clock.ElapsedMilliseconds >= state.MaxDurationMs))
            {
                state.Aborted = true;
                return true;
            }

            if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0)
                return false;

            if (entry.IsDirectory)
            {
                if (currentDepth < state.MaxDepth && !IsSkippedDirectoryName(entry.FileName))
                {
                    try
                    {
                        var subPath = Path.TrimEndingDirectorySeparator(entry.ToFullPath());
                        if (state.VisitedDirs.Add(subPath))
                            state.Stack.Push((subPath, currentDepth + 1));
                    }
                    catch
                    {
                    }
                }

                return false;
            }

            var extension = Path.GetExtension(entry.FileName);
            if (!IsSupportedImageExtension(extension))
                return false;

            var lastWriteUtc = entry.LastWriteTimeUtc;
            var creationUtc = entry.CreationTimeUtc;
            var chosenUtc = creationUtc.Year >= 1980 && creationUtc <= lastWriteUtc.AddSeconds(1)
                ? (creationUtc < lastWriteUtc ? creationUtc : lastWriteUtc)
                : lastWriteUtc;

            if (chosenUtc >= state.WindowStart && chosenUtc <= state.WindowEnd)
                state.MatchedCount++;

            return false;
        }
    }
}
