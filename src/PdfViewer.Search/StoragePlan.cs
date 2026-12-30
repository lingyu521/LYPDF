// SPDX-License-Identifier: GPL-3.0-only
namespace PdfViewer.Search;

internal sealed record Layout(Volume Volume, string Device, uint Bus, bool? Seek, int Workers)
{
    internal static Layout Detect(Volume v)
    {
        string id = "unknown"; uint bus = 0; bool? seek = null;
        // Zero desired access. Only request the device number, bus and seek penalty.
        // None of these calls reads a sector or changes a volume setting.
        using var h = W.CreateFile(@"\\.\" + v.Key, 0, 7, 0, 3, 0, 0);
        if (!h.IsInvalid)
        {
            byte[] output = new byte[1024];
            if (W.DeviceIoControl(h, 0x2d1080, null, 0, output, output.Length, out int size, 0) && size >= 12)
                id = "disk-" + W.U32(output, 4);
            else if (W.DeviceIoControl(h, 0x560000, null, 0, output, output.Length, out size, 0) && size >= 32 && W.U32(output, 0) == 1)
                id = "disk-" + W.U32(output, 8);
            byte[] query = new byte[12];
            if (W.DeviceIoControl(h, 0x2d1400, query, query.Length, output, output.Length, out size, 0) && size >= 32) bus = W.U32(output, 28);
            W.Set32(query, 0, 7);
            if (W.DeviceIoControl(h, 0x2d1400, query, query.Length, output, output.Length, out size, 0) && size >= 9) seek = output[8] != 0;
        }
        int width = seek == true || id == "unknown" ? 1 : bus == 17 ? (v.Root == Path.GetPathRoot(Environment.SystemDirectory) ? 4 : 2) : seek == false || bus == 7 ? 2 : 1;
        return new(v, id, bus, seek, Math.Min(width, Math.Max(1, Environment.ProcessorCount / 4)));
    }

    // Preserve the six-volume upper bound. Never issue two concurrent scans of one spindle.
    internal static void Schedule(Volume[] volumes, CancellationToken token, Action<Volume, int> job)
    {
        var groups = volumes.Select(Detect).GroupBy(x => x.Device).Select(g => g.ToArray()).ToArray();
        int slots = Math.Clamp(Environment.ProcessorCount / 2, 1, 14);
        int parallel = Math.Max(1, Math.Min(Math.Min(6, groups.Length), slots));
        int extra = Math.Max(0, slots - parallel);
        Parallel.ForEach(groups, new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = token }, group =>
        {
            foreach (var item in group)
            {
                token.ThrowIfCancellationRequested();
                int reserve;
                lock (groups) { reserve = group.Length > 1 ? 0 : Math.Min(item.Workers - 1, extra); extra -= reserve; }
                try { job(item.Volume, 1 + reserve); }
                finally { lock (groups) extra += reserve; }
            }
        });
    }
}
