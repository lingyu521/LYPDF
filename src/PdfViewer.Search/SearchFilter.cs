// SPDX-License-Identifier: GPL-3.0-only
namespace PdfViewer.Search;

/// <summary>Session-only metadata constraints. Both dates refer to inclusive local calendar days.</summary>
public sealed record SearchFilter(string? Drive = null, string? Folder = null,
    DateOnly? From = null, DateOnly? To = null, bool NameOnly = false, bool LocalOnly = false);

internal readonly record struct FilterBounds(string? Prefix, uint Flags, long Start, long Until)
{
    const uint Local = 1, Empty = 2;
    internal bool Active => Prefix != null || Flags != 0 || Until != 0;

    internal static FilterBounds Create(SearchFilter? filter, TimeZoneInfo? zone = null)
    {
        if (filter == null) return default;
        string? prefix = null;
        uint flags = filter.LocalOnly ? Local : 0;
        if (!string.IsNullOrEmpty(filter.Drive))
        {
            string drive = filter.Drive.Replace('/', '\\');
            if (drive.Length is < 2 or > 3 || !char.IsAsciiLetter(drive[0]) || drive[1] != ':' ||
                (drive.Length == 3 && drive[2] != '\\')) throw new ArgumentException("请选择本机磁盘。");
            prefix = drive[..2];
        }
        if (!string.IsNullOrEmpty(filter.Folder))
        {
            string path = filter.Folder.Replace('/', '\\');
            // Pure path processing. Do not stat a typed path, resolve a share or recall cloud content.
            if (path.Length is < 3 or > 32767 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
                path.AsSpan(3).ContainsAny(":*?\"<>|".AsSpan()) || path.Any(char.IsControl) ||
                path.Split('\\').Any(c => c is "." or "..")) throw new ArgumentException("请选择本机完整文件夹路径。");
            if (prefix != null && !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) flags |= Empty;
            prefix = Walker.Trim(Path.GetFullPath(path));
        }
        if (filter.From == null && filter.To == null) return new(prefix, flags, 0, 0);
        if (filter.From > filter.To) throw new ArgumentException("开始日期不能晚于结束日期。");

        zone ??= TimeZoneInfo.Local;
        // Unknown timestamps are zero. Convert both midnights independently across DST.
        long start = filter.From is { } from ? Math.Max(1, Midnight(from, zone)) : 1;
        long end = filter.To is { } to && to != DateOnly.MaxValue
            ? Midnight(to.AddDays(1), zone) : DateTime.MaxValue.Ticks + 1;
        if (end <= start) flags |= Empty;
        return new(prefix, flags, start, end);
    }

    static long Midnight(DateOnly day, TimeZoneInfo zone)
    {
        var point = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(point)) point = point.AddMinutes(1);
        if (zone.IsAmbiguousTime(point))
            return Math.Max(0, point.Ticks - zone.GetAmbiguousTimeOffsets(point).Max().Ticks);
        return TimeZoneInfo.ConvertTimeToUtc(point, zone).Ticks;
    }

    internal bool Contains(Hit hit) =>
        (Flags & Empty) == 0 &&
        ((Flags & Local) == 0 || hit.State is Presence.Local or Presence.Synced) &&
        (Until == 0 || hit.LastWriteUtcTicks >= Start && hit.LastWriteUtcTicks < Until) &&
        (Prefix == null || Walker.Under(hit.Folder, Prefix));
}
