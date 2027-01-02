using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Win32;

namespace Tactus.Core;

public sealed partial class ScreenshotMatcherService
{
    public static readonly TimeSpan PreSessionTolerance = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan PostSessionTolerance = TimeSpan.FromSeconds(120);
    public static readonly TimeSpan ExifProximityWindow = TimeSpan.FromHours(48);

    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png",
        ".jpg",
        ".jpeg",
        ".webp",
        ".bmp"
    };

    private static readonly HashSet<string> SkippedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "thumbnails",
        ".git",
        "$RECYCLE.BIN",
        "System Volume Information"
    };

    private readonly TactusDb _db;
    private readonly TimeZoneInfo _localTimeZone;

    public ScreenshotMatcherService(TactusDb db, TimeZoneInfo? localTimeZone = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _localTimeZone = localTimeZone ?? TimeZoneInfo.Local;
    }

    public Task<ScreenshotScanResult> ScanAndSyncAsync(
        CancellationToken cancellationToken = default,
        DateTimeOffset? utcNow = null,
        IProgress<ScreenshotScanProgress>? progress = null) =>
        Task.Run(() => ScanAndSync(cancellationToken, utcNow, progress), cancellationToken);

    public ScreenshotScanResult ScanAndSync(
        CancellationToken cancellationToken = default,
        DateTimeOffset? utcNow = null,
        IProgress<ScreenshotScanProgress>? progress = null)
    {
        var nowUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var configuredFolders = _db.GetScreenshotFolders();
        var configuredRootSet = new HashSet<string>(configuredFolders, StringComparer.OrdinalIgnoreCase);

        List<CachedScreenshot> existingRows;
        List<Game> allGames;
        List<Session> allSessions;

        using (var conn = _db.OpenConnection())
        {
            existingRows = _db.GetAllCachedScreenshots(conn, null);
            allGames = TactusDb.GetAllGames(conn, null, includeHidden: true);
            allSessions = TactusDb.GetAllSessions(conn, null);
        }

        var existingByPath = new Dictionary<string, CachedScreenshot>(existingRows.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var row in existingRows)
            existingByPath[row.FilePath] = row;

        var discoveredPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var accessibleRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skippedFoldersBox = new int[1];

        var upserts = new List<CachedScreenshot>();
        var matchUpdates = new List<(long Id, long? MatchedGameId, long? MatchedSessionId)>();
        var deleteIds = new List<long>();

        var gameHints = BuildGameHints(allGames);
        var matchableSessions = BuildMatchableSessions(allSessions, nowUtc);
        var hasSessions = matchableSessions.Count > 0;

        var totalIndexed = 0;
        var matchedCount = 0;
        var checkedFiles = 0;
        var exifReadsAttempted = 0;
        var progressClock = progress is not null ? Stopwatch.StartNew() : null;
        long lastProgressReportMs = -1000;

        foreach (var root in configuredFolders)
        {
            cancellationToken.ThrowIfCancellationRequested();

            bool rootExists;
            try
            {
                rootExists = Directory.Exists(root);
            }
            catch
            {
                rootExists = false;
            }

            if (!rootExists)
            {
                skippedFoldersBox[0]++;
                continue;
            }

            accessibleRoots.Add(root);
            foreach (var filePath in EnumerateImagesStreaming(root, cancellationToken, skippedFoldersBox))
            {
                cancellationToken.ThrowIfCancellationRequested();

                string fullPath;
                long fileSize;
                DateTime lastWriteRawUtc;
                DateTime creationRawUtc;
                try
                {
                    fullPath = Path.GetFullPath(filePath);
                    if (!discoveredPaths.Add(fullPath))
                        continue;

                    var info = new FileInfo(fullPath);
                    if (!info.Exists)
                        continue;

                    fileSize = info.Length;
                    lastWriteRawUtc = DateTime.SpecifyKind(info.LastWriteTimeUtc, DateTimeKind.Utc);
                    creationRawUtc = DateTime.SpecifyKind(info.CreationTimeUtc, DateTimeKind.Utc);
                }
                catch
                {
                    continue;
                }

                checkedFiles++;

                var lastWriteUtc = new DateTimeOffset(lastWriteRawUtc, TimeSpan.Zero);
                var existing = existingByPath.TryGetValue(fullPath, out var found) ? found : null;
                var isUnchanged = existing is not null
                    && existing.FileSizeBytes == fileSize
                    && string.Equals(existing.RootFolder, root, StringComparison.OrdinalIgnoreCase)
                    && Math.Abs((existing.LastWriteUtc - lastWriteUtc).TotalSeconds) < 0.001;

                DateTimeOffset capturedUtc;
                if (isUnchanged && existing is not null)
                {
                    capturedUtc = existing.CapturedUtc;
                }
                else
                {
                    capturedUtc = ResolveCapturedUtcFast(
                        fullPath,
                        lastWriteRawUtc,
                        creationRawUtc,
                        hasSessions,
                        matchableSessions,
                        _localTimeZone,
                        ref exifReadsAttempted);
                }

                (long? matchedGameId, long? matchedSessionId) = hasSessions
                    ? MatchSessionForScreenshot(capturedUtc, fullPath, matchableSessions, gameHints)
                    : (null, null);

                totalIndexed++;
                if (matchedSessionId.HasValue)
                    matchedCount++;

                if (isUnchanged && existing is not null)
                {
                    if (existing.MatchedGameId != matchedGameId || existing.MatchedSessionId != matchedSessionId)
                        matchUpdates.Add((existing.Id, matchedGameId, matchedSessionId));
                }
                else
                {
                    upserts.Add(new CachedScreenshot
                    {
                        FilePath = fullPath,
                        RootFolder = root,
                        FileSizeBytes = fileSize,
                        LastWriteUtc = lastWriteUtc,
                        CapturedUtc = capturedUtc,
                        MatchedGameId = matchedGameId,
                        MatchedSessionId = matchedSessionId
                    });
                }

                if (progress is not null && progressClock is not null)
                {
                    var elapsedMs = progressClock.ElapsedMilliseconds;
                    if (checkedFiles == 1 || checkedFiles % 25 == 0 || (elapsedMs - lastProgressReportMs) >= 120)
                    {
                        lastProgressReportMs = elapsedMs;
                        progress.Report(new ScreenshotScanProgress(checkedFiles, matchedCount));
                    }
                }
            }
        }

        progress?.Report(new ScreenshotScanProgress(checkedFiles, matchedCount));

        foreach (var existing in existingRows)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!configuredRootSet.Contains(existing.RootFolder))
            {
                deleteIds.Add(existing.Id);
                continue;
            }

            if (accessibleRoots.Contains(existing.RootFolder))
            {
                if (!discoveredPaths.Contains(existing.FilePath))
                    deleteIds.Add(existing.Id);
                continue;
            }

            // Root folder is missing. If its drive root exists, the folder was deleted; prune stale rows.
            // If its drive root does not exist (disconnected external drive), preserve cached rows safely.
            var driveRoot = Path.GetPathRoot(existing.RootFolder);
            if (!string.IsNullOrEmpty(driveRoot) && Directory.Exists(driveRoot))
            {
                deleteIds.Add(existing.Id);
            }
            else
            {
                totalIndexed++;
                if (existing.MatchedSessionId.HasValue)
                    matchedCount++;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        _db.ApplyScreenshotCacheSync(upserts, matchUpdates, deleteIds, nowUtc);

        return new ScreenshotScanResult
        {
            TotalIndexed = totalIndexed,
            AddedOrUpdatedCount = upserts.Count,
            RemovedCount = deleteIds.Count,
            MatchedCount = matchedCount,
            SkippedFoldersCount = skippedFoldersBox[0],
            ExifReadsAttempted = exifReadsAttempted,
            CompletedAtUtc = nowUtc
        };
    }

    private static DateTimeOffset ResolveCapturedUtcFast(
        string fullPath,
        DateTime lastWriteUtc,
        DateTime creationUtc,
        bool hasSessions,
        IReadOnlyList<MatchableSession> matchableSessions,
        TimeZoneInfo localTimeZone,
        ref int exifReadsAttempted)
    {
        if (hasSessions && IsJpegExtension(fullPath) && IsNearAnySession(lastWriteUtc, creationUtc, matchableSessions))
        {
            exifReadsAttempted++;
            if (TryExtractExifDateTimeOriginalLocal(fullPath, out var exifLocal))
            {
                var unspecified = DateTime.SpecifyKind(exifLocal, DateTimeKind.Unspecified);
                var utc = ConvertLocalTimeToUtcSafe(unspecified, localTimeZone);
                return new DateTimeOffset(utc, TimeSpan.Zero);
            }
        }

        var chosenUtc = creationUtc.Year >= 1980 && creationUtc <= lastWriteUtc.AddSeconds(1)
            ? (creationUtc < lastWriteUtc ? creationUtc : lastWriteUtc)
            : lastWriteUtc;

        return new DateTimeOffset(chosenUtc, TimeSpan.Zero);
    }

    private static bool IsJpegExtension(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsNearAnySession(
        DateTime lastWriteUtc,
        DateTime creationUtc,
        IReadOnlyList<MatchableSession> sessions)
    {
        var lw = new DateTimeOffset(lastWriteUtc, TimeSpan.Zero);
        var hasValidCreation = creationUtc.Year >= 1980;
        var ct = hasValidCreation ? new DateTimeOffset(creationUtc, TimeSpan.Zero) : default;

        for (int i = 0; i < sessions.Count; i++)
        {
            var s = sessions[i];
            var min = s.StartedAtUtc - ExifProximityWindow;
            var max = s.EffectiveEndedAtUtc + ExifProximityWindow;

            if (lw >= min && lw <= max)
                return true;

            if (hasValidCreation && ct >= min && ct <= max)
                return true;
        }

        return false;
    }

    public static IReadOnlyList<string> DetectStandardScreenshotFolders()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var found = new List<string>();

        void TryAdd(string? path)
        {
            var norm = TactusDb.NormalizeWatchedFolderPath(path);
            if (norm is not null && Directory.Exists(norm) && seen.Add(norm))
                found.Add(norm);
        }

        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (!string.IsNullOrEmpty(pictures))
            TryAdd(Path.Combine(pictures, "Screenshots"));

        var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        if (!string.IsNullOrEmpty(videos))
            TryAdd(Path.Combine(videos, "Captures"));

        var steamRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var regPath = key?.GetValue("SteamPath") as string;
            if (!string.IsNullOrWhiteSpace(regPath))
                steamRoots.Add(regPath.Replace('/', '\\'));
        }
        catch
        {
        }

        var progX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrEmpty(progX86))
            steamRoots.Add(Path.Combine(progX86, "Steam"));

        foreach (var steamRoot in steamRoots)
        {
            var userdata = Path.Combine(steamRoot, "userdata");
            if (!Directory.Exists(userdata))
                continue;

            try
            {
                foreach (var userDir in Directory.EnumerateDirectories(userdata))
                {
                    var remoteDir = Path.Combine(userDir, "760", "remote");
                    TryAdd(remoteDir);
                }
            }
            catch
            {
            }
        }

        return found;
    }

    public static DateTimeOffset ExtractCapturedUtc(
        string filePath,
        FileInfo? fileInfo = null,
        TimeZoneInfo? localTimeZone = null)
    {
        var tz = localTimeZone ?? TimeZoneInfo.Local;

        if (TryExtractExifDateTimeOriginalLocal(filePath, out var exifLocal))
        {
            var unspecified = DateTime.SpecifyKind(exifLocal, DateTimeKind.Unspecified);
            var utc = ConvertLocalTimeToUtcSafe(unspecified, tz);
            return new DateTimeOffset(utc, TimeSpan.Zero);
        }

        var info = fileInfo ?? new FileInfo(filePath);
        var lastWriteUtc = DateTime.SpecifyKind(info.LastWriteTimeUtc, DateTimeKind.Utc);
        var creationUtc = DateTime.SpecifyKind(info.CreationTimeUtc, DateTimeKind.Utc);

        var chosenUtc = creationUtc.Year >= 1980 && creationUtc <= lastWriteUtc.AddSeconds(1)
            ? (creationUtc < lastWriteUtc ? creationUtc : lastWriteUtc)
            : lastWriteUtc;

        return new DateTimeOffset(chosenUtc, TimeSpan.Zero);
    }

    internal static DateTime ConvertLocalTimeToUtcSafe(DateTime localUnspecified, TimeZoneInfo tz)
    {
        if (tz.IsInvalidTime(localUnspecified))
        {
            // DST spring-forward gap: nudge forward by 1 hour so conversion never throws.
            var adjusted = localUnspecified.AddHours(1);
            return TimeZoneInfo.ConvertTimeToUtc(adjusted, tz);
        }

        return TimeZoneInfo.ConvertTimeToUtc(localUnspecified, tz);
    }

    public static bool TryExtractExifDateTimeOriginalLocal(string filePath, out DateTime localDateTime)
    {
        localDateTime = default;
        var ext = Path.GetExtension(filePath);
        if (!ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) &&
            !ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) &&
            !ext.Equals(".png", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (ext.Equals(".png", StringComparison.OrdinalIgnoreCase))
                return TryReadPngExifDateTime(fs, out localDateTime);

            return TryReadJpegExifDateTime(fs, out localDateTime);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryReadJpegExifDateTime(Stream stream, out DateTime localDateTime)
    {
        localDateTime = default;
        Span<byte> header = stackalloc byte[2];
        if (!ReadExact(stream, header) || header[0] != 0xFF || header[1] != 0xD8)
            return false;

        Span<byte> markerBuf = stackalloc byte[4];
        while (stream.Position < stream.Length)
        {
            var b = stream.ReadByte();
            if (b < 0)
                return false;
            if (b != 0xFF)
                continue;

            int marker;
            do
            {
                marker = stream.ReadByte();
                if (marker < 0)
                    return false;
            }
            while (marker == 0xFF);

            if (marker == 0xDA || marker == 0xD9) // SOS or EOI
                return false;

            if (marker is >= 0xD0 and <= 0xD7 or 0x01) // standalone markers
                continue;

            if (!ReadExact(stream, markerBuf[..2]))
                return false;

            int segLen = BinaryPrimitives.ReadUInt16BigEndian(markerBuf[..2]);
            if (segLen < 2)
                return false;

            int payloadLen = segLen - 2;
            if (marker == 0xE1 && payloadLen >= 14 && payloadLen <= 2 * 1024 * 1024)
            {
                var payload = new byte[payloadLen];
                if (!ReadExact(stream, payload))
                    return false;

                if (payload[0] == (byte)'E' && payload[1] == (byte)'x' && payload[2] == (byte)'i' &&
                    payload[3] == (byte)'f' && payload[4] == 0 && payload[5] == 0)
                {
                    if (TryParseTiffExifDateTime(payload.AsSpan(6), out localDateTime))
                        return true;
                }
            }
            else
            {
                if (stream.Position + payloadLen > stream.Length)
                    return false;
                stream.Seek(payloadLen, SeekOrigin.Current);
            }
        }

        return false;
    }

    private static bool TryReadPngExifDateTime(Stream stream, out DateTime localDateTime)
    {
        localDateTime = default;
        Span<byte> sig = stackalloc byte[8];
        if (!ReadExact(stream, sig) ||
            sig[0] != 0x89 || sig[1] != 0x50 || sig[2] != 0x4E || sig[3] != 0x47 ||
            sig[4] != 0x0D || sig[5] != 0x0A || sig[6] != 0x1A || sig[7] != 0x0A)
        {
            return false;
        }

        Span<byte> chunkHeader = stackalloc byte[8];
        while (ReadExact(stream, chunkHeader))
        {
            uint len = BinaryPrimitives.ReadUInt32BigEndian(chunkHeader[..4]);
            bool isExif = chunkHeader[4] == (byte)'e' && chunkHeader[5] == (byte)'X' &&
                          chunkHeader[6] == (byte)'I' && chunkHeader[7] == (byte)'f';
            bool isIend = chunkHeader[4] == (byte)'I' && chunkHeader[5] == (byte)'E' &&
                          chunkHeader[6] == (byte)'N' && chunkHeader[7] == (byte)'D';

            if (isIend)
                return false;

            if (isExif && len >= 8 && len <= 2 * 1024 * 1024)
            {
                var payload = new byte[len];
                if (!ReadExact(stream, payload))
                    return false;
                if (TryParseTiffExifDateTime(payload, out localDateTime))
                    return true;
                if (stream.Position + 4 <= stream.Length)
                    stream.Seek(4, SeekOrigin.Current); // CRC
            }
            else
            {
                long skip = (long)len + 4;
                if (stream.Position + skip > stream.Length)
                    return false;
                stream.Seek(skip, SeekOrigin.Current);
            }
        }

        return false;
    }

    private static bool TryParseTiffExifDateTime(ReadOnlySpan<byte> tiff, out DateTime localDateTime)
    {
        localDateTime = default;
        if (tiff.Length < 8)
            return false;

        bool littleEndian;
        if (tiff[0] == (byte)'I' && tiff[1] == (byte)'I')
            littleEndian = true;
        else if (tiff[0] == (byte)'M' && tiff[1] == (byte)'M')
            littleEndian = false;
        else
            return false;

        ushort magic = ReadU16(tiff, 2, littleEndian);
        if (magic != 42)
            return false;

        uint ifd0Offset = ReadU32(tiff, 4, littleEndian);
        if (ifd0Offset >= (uint)tiff.Length)
            return false;

        uint? exifIfdOffset = null;
        DateTime? ifd0DateTime = null;

        if (TryScanIfd(tiff, (int)ifd0Offset, littleEndian, out var foundExifPtr, out var foundIfd0Dt))
        {
            exifIfdOffset = foundExifPtr;
            ifd0DateTime = foundIfd0Dt;
        }

        if (exifIfdOffset.HasValue && exifIfdOffset.Value < (uint)tiff.Length)
        {
            if (TryReadExifSubIfdDateTime(tiff, (int)exifIfdOffset.Value, littleEndian, out localDateTime))
                return true;
        }

        if (ifd0DateTime.HasValue)
        {
            localDateTime = ifd0DateTime.Value;
            return true;
        }

        return false;
    }

    private static bool TryScanIfd(
        ReadOnlySpan<byte> tiff,
        int offset,
        bool littleEndian,
        out uint? exifIfdOffset,
        out DateTime? dateTimeTag)
    {
        exifIfdOffset = null;
        dateTimeTag = null;

        if (offset < 0 || offset + 2 > tiff.Length)
            return false;

        ushort count = ReadU16(tiff, offset, littleEndian);
        int pos = offset + 2;
        for (int i = 0; i < count; i++)
        {
            int entryPos = pos + i * 12;
            if (entryPos + 12 > tiff.Length)
                break;

            ushort tag = ReadU16(tiff, entryPos, littleEndian);
            ushort type = ReadU16(tiff, entryPos + 2, littleEndian);
            uint valCount = ReadU32(tiff, entryPos + 4, littleEndian);

            if (tag == 0x8769 && (type == 4 || type == 3)) // ExifIFDPointer
            {
                exifIfdOffset = ReadU32(tiff, entryPos + 8, littleEndian);
            }
            else if (tag == 0x0132 && type == 2 && valCount >= 19) // DateTime
            {
                if (TryReadAsciiDateTime(tiff, entryPos + 8, (int)valCount, littleEndian, out var dt))
                    dateTimeTag = dt;
            }
        }

        return exifIfdOffset.HasValue || dateTimeTag.HasValue;
    }

    private static bool TryReadExifSubIfdDateTime(
        ReadOnlySpan<byte> tiff,
        int offset,
        bool littleEndian,
        out DateTime localDateTime)
    {
        localDateTime = default;
        if (offset < 0 || offset + 2 > tiff.Length)
            return false;

        ushort count = ReadU16(tiff, offset, littleEndian);
        int pos = offset + 2;
        DateTime? digitized = null;

        for (int i = 0; i < count; i++)
        {
            int entryPos = pos + i * 12;
            if (entryPos + 12 > tiff.Length)
                break;

            ushort tag = ReadU16(tiff, entryPos, littleEndian);
            ushort type = ReadU16(tiff, entryPos + 2, littleEndian);
            uint valCount = ReadU32(tiff, entryPos + 4, littleEndian);

            if (tag == 0x9003 && type == 2 && valCount >= 19) // DateTimeOriginal
            {
                if (TryReadAsciiDateTime(tiff, entryPos + 8, (int)valCount, littleEndian, out localDateTime))
                    return true;
            }
            else if (tag == 0x9004 && type == 2 && valCount >= 19) // DateTimeDigitized
            {
                if (TryReadAsciiDateTime(tiff, entryPos + 8, (int)valCount, littleEndian, out var dt))
                    digitized = dt;
            }
        }

        if (digitized.HasValue)
        {
            localDateTime = digitized.Value;
            return true;
        }

        return false;
    }

    private static bool TryReadAsciiDateTime(
        ReadOnlySpan<byte> tiff,
        int valueFieldOffset,
        int count,
        bool littleEndian,
        out DateTime localDateTime)
    {
        localDateTime = default;
        if (count < 19 || count > 64)
            return false;

        uint strOffset = ReadU32(tiff, valueFieldOffset, littleEndian);
        if (strOffset >= (uint)tiff.Length || strOffset + count > (uint)tiff.Length)
            return false;

        var raw = Encoding.ASCII.GetString(tiff.Slice((int)strOffset, count)).TrimEnd('\0', ' ');
        if (raw.Length < 19)
            return false;

        return DateTime.TryParseExact(
            raw[..19],
            "yyyy:MM:dd HH:mm:ss",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out localDateTime);
    }

    private static ushort ReadU16(ReadOnlySpan<byte> data, int offset, bool littleEndian) =>
        littleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2))
            : BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset, 2));

    private static uint ReadU32(ReadOnlySpan<byte> data, int offset, bool littleEndian) =>
        littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4))
            : BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset, 4));

    private static bool ReadExact(Stream stream, Span<byte> buffer)
    {
        int totalRead = 0;
        while (totalRead < buffer.Length)
        {
            int read = stream.Read(buffer[totalRead..]);
            if (read <= 0)
                return false;
            totalRead += read;
        }

        return true;
    }

    private static IEnumerable<string> EnumerateImagesStreaming(
        string rootFolder,
        CancellationToken cancellationToken,
        int[] skippedFoldersBox)
    {
        var stack = new Stack<string>();
        stack.Push(rootFolder);

        var fileOptions = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        var dirOptions = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
        };

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentDir = stack.Pop();

            IEnumerator<string>? fileEnum = null;
            try
            {
                fileEnum = Directory.EnumerateFiles(currentDir, "*", fileOptions).GetEnumerator();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PathTooLongException or DirectoryNotFoundException)
            {
                skippedFoldersBox[0]++;
                continue;
            }

            using (fileEnum)
            {
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    bool moved;
                    try
                    {
                        moved = fileEnum.MoveNext();
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PathTooLongException or DirectoryNotFoundException)
                    {
                        skippedFoldersBox[0]++;
                        break;
                    }

                    if (!moved)
                        break;

                    var path = fileEnum.Current;
                    var ext = Path.GetExtension(path);
                    if (SupportedExtensions.Contains(ext))
                        yield return path;
                }
            }

            try
            {
                using var dirEnum = Directory.EnumerateDirectories(currentDir, "*", dirOptions).GetEnumerator();
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    bool moved;
                    try
                    {
                        moved = dirEnum.MoveNext();
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PathTooLongException or DirectoryNotFoundException)
                    {
                        skippedFoldersBox[0]++;
                        break;
                    }

                    if (!moved)
                        break;

                    var subDir = dirEnum.Current;
                    var name = Path.GetFileName(subDir);
                    if (string.IsNullOrEmpty(name) || SkippedDirectoryNames.Contains(name))
                        continue;

                    stack.Push(subDir);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PathTooLongException or DirectoryNotFoundException)
            {
                skippedFoldersBox[0]++;
            }
        }
    }

    private readonly record struct MatchableSession(
        long SessionId,
        long GameId,
        DateTimeOffset StartedAtUtc,
        DateTimeOffset EffectiveEndedAtUtc);

    private readonly record struct GameHint(
        long GameId,
        string NormalizedName,
        IReadOnlyList<string> Tokens);

    private static List<MatchableSession> BuildMatchableSessions(List<Session> sessions, DateTimeOffset nowUtc)
    {
        var list = new List<MatchableSession>(sessions.Count);
        foreach (var s in sessions)
        {
            var effectiveEnd = s.IsOpen
                ? (nowUtc >= s.StartedAtUtc ? nowUtc : s.StartedAtUtc)
                : (s.EndedAtUtc >= s.StartedAtUtc ? s.EndedAtUtc : s.StartedAtUtc);

            list.Add(new MatchableSession(s.Id, s.GameId, s.StartedAtUtc, effectiveEnd));
        }

        return list;
    }

    private static Dictionary<long, GameHint> BuildGameHints(List<Game> games)
    {
        var map = new Dictionary<long, GameHint>(games.Count);
        foreach (var game in games)
        {
            var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var normName = NormalizeAlphaNum(game.DisplayName);
            if (normName.Length >= 3)
                tokens.Add(normName);

            foreach (var word in game.DisplayName.Split([' ', '-', '_', ':', '.', '/', '\\'], StringSplitOptions.RemoveEmptyEntries))
            {
                var w = NormalizeAlphaNum(word);
                if (w.Length >= 4)
                    tokens.Add(w);
            }

            if (!string.IsNullOrWhiteSpace(game.ExeName))
            {
                var exeStem = NormalizeAlphaNum(Path.GetFileNameWithoutExtension(game.ExeName));
                if (exeStem.Length >= 3)
                    tokens.Add(exeStem);
            }

            if (!string.IsNullOrWhiteSpace(game.ExePath))
            {
                var parent = Path.GetFileName(Path.GetDirectoryName(game.ExePath));
                var normParent = NormalizeAlphaNum(parent);
                if (normParent.Length >= 3)
                    tokens.Add(normParent);
            }

            map[game.Id] = new GameHint(game.Id, normName, tokens.ToList());
        }

        return map;
    }

    private static (long? GameId, long? SessionId) MatchSessionForScreenshot(
        DateTimeOffset capturedUtc,
        string filePath,
        IReadOnlyList<MatchableSession> sessions,
        IReadOnlyDictionary<long, GameHint> gameHints)
    {
        MatchableSession? best = null;
        bool bestExact = false;
        double bestBoundaryDistance = double.MaxValue;
        bool bestHintMatch = false;

        string? normalizedPathHint = null;

        foreach (var session in sessions)
        {
            var windowStart = session.StartedAtUtc - PreSessionTolerance;
            var windowEnd = session.EffectiveEndedAtUtc + PostSessionTolerance;

            if (capturedUtc < windowStart || capturedUtc > windowEnd)
                continue;

            var isExact = capturedUtc >= session.StartedAtUtc && capturedUtc <= session.EffectiveEndedAtUtc;
            double boundaryDistance = isExact
                ? 0.0
                : capturedUtc < session.StartedAtUtc
                    ? (session.StartedAtUtc - capturedUtc).TotalSeconds
                    : (capturedUtc - session.EffectiveEndedAtUtc).TotalSeconds;

            bool hintMatch = false;
            if (gameHints.TryGetValue(session.GameId, out var hint))
            {
                normalizedPathHint ??= BuildPathHintText(filePath);
                hintMatch = MatchesGameHint(normalizedPathHint, hint);
            }

            if (best is null || IsBetterCandidate(
                isExact, boundaryDistance, hintMatch, session,
                bestExact, bestBoundaryDistance, bestHintMatch, best.Value))
            {
                best = session;
                bestExact = isExact;
                bestBoundaryDistance = boundaryDistance;
                bestHintMatch = hintMatch;
            }
        }

        return best.HasValue ? (best.Value.GameId, best.Value.SessionId) : (null, null);
    }

    private static bool IsBetterCandidate(
        bool exactA, double distA, bool hintA, MatchableSession a,
        bool exactB, double distB, bool hintB, MatchableSession b)
    {
        if (exactA != exactB)
            return exactA;

        if (Math.Abs(distA - distB) > 0.001)
            return distA < distB;

        if (hintA != hintB)
            return hintA;

        if (a.StartedAtUtc != b.StartedAtUtc)
            return a.StartedAtUtc > b.StartedAtUtc;

        return a.SessionId < b.SessionId;
    }

    private static string BuildPathHintText(string filePath)
    {
        var fileName = Path.GetFileNameWithoutExtension(filePath);
        var parentDir = Path.GetDirectoryName(filePath);
        var parentName = string.IsNullOrEmpty(parentDir) ? string.Empty : Path.GetFileName(parentDir);
        var grandParentDir = string.IsNullOrEmpty(parentDir) ? null : Path.GetDirectoryName(parentDir);
        var grandParentName = string.IsNullOrEmpty(grandParentDir) ? string.Empty : Path.GetFileName(grandParentDir);

        return NormalizeAlphaNum($"{grandParentName} {parentName} {fileName}");
    }

    private static bool MatchesGameHint(string normalizedPathHint, GameHint hint)
    {
        if (string.IsNullOrEmpty(normalizedPathHint))
            return false;

        if (!string.IsNullOrEmpty(hint.NormalizedName) &&
            normalizedPathHint.Contains(hint.NormalizedName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var token in hint.Tokens)
        {
            if (normalizedPathHint.Contains(token, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static string NormalizeAlphaNum(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch))
                sb.Append(char.ToLowerInvariant(ch));
        }

        return sb.ToString();
    }
}
