using System.Runtime.InteropServices;

namespace YFRemote.Server.Services;

// DISPLAYCONFIG_PATH_INFO: ein Weg vom Desktop-Ausschnitt (Source) zum Monitor (Target).
[StructLayout(LayoutKind.Sequential)]
internal struct DisplayPath
{
    public const uint Active = 1;
    public const uint VirtualMode = 8;
    public const uint NoMode = uint.MaxValue;

    public uint SourceAdapterLow;
    public int SourceAdapterHigh;
    public uint SourceId;
    // Zwei Haelften, weil die Abfrage QDC_VIRTUAL_MODE_AWARE nennt, auch ohne VirtualMode in Flags: unten
    // die Klongruppe, oben der Index in die Modusliste.
    public uint SourceMode;
    public uint SourceStatus;
    public uint TargetAdapterLow;
    public int TargetAdapterHigh;
    public uint TargetId;
    // Ebenso: unten der Index des Desktopbilds, oben der des Signals.
    public uint TargetMode;
    public uint OutputTechnology;
    public uint Rotation;
    public uint Scaling;
    public uint RefreshNumerator;
    public uint RefreshDenominator;
    public uint ScanLineOrdering;
    public int TargetAvailable;
    public uint TargetStatus;
    public uint Flags;

    public readonly bool IsActive => (Flags & Active) != 0;
    public readonly bool IsVirtual => (Flags & VirtualMode) != 0;
    public readonly (uint, int, uint) Source => (SourceAdapterLow, SourceAdapterHigh, SourceId);
    public readonly string Monitor => $"{TargetAdapterHigh:x}-{TargetAdapterLow:x}-{TargetId}";
    public readonly int SourceModeIndex => (int)(SourceMode >> 16);
}

// DISPLAYCONFIG_MODE_INFO; die Felder ab Width gelten nur fuer einen Desktop-Ausschnitt (InfoType 1).
[StructLayout(LayoutKind.Sequential, Size = 64)]
internal struct DisplayModeInfo
{
    public const uint SourceType = 1;

    public uint InfoType;
    public uint Id;
    public uint AdapterLow;
    public int AdapterHigh;
    public uint Width;
    public uint Height;
    public uint PixelFormat;
    public int X;
    public int Y;
}

// Rechnet aus, was Windows an Wegen und Modi bekommen muss, damit genau ein Monitor sich aendert.
// Vorlage: "CCD example code" in der Treiberdokumentation von Microsoft. Zwei Monitore zeigen dasselbe,
// wenn ihre Ausschnitte an derselben Stelle liegen; der Hauptmonitor liegt bei 0,0.
internal static class DisplayTopology
{
    public static IReadOnlyList<DisplayMonitor> Describe(
        IReadOnlyList<DisplayPath> paths,
        IReadOnlyList<DisplayModeInfo> modes,
        Func<DisplayPath, string> name)
    {
        var active = ActivePaths(paths);
        // Feste Reihenfolge, damit die Nummern beim Umschalten bleiben.
        return
        [
            .. paths.Where(path => path.TargetAvailable != 0)
                .DistinctBy(path => path.Monitor)
                .OrderBy(path => path.TargetAdapterHigh).ThenBy(path => path.TargetAdapterLow).ThenBy(path => path.TargetId)
                .Select(path =>
                {
                    var index = active.FindIndex(other => other.Monitor == path.Monitor);
                    if (index < 0 || SourceModeOf(active[index], modes) is not { } mode)
                    {
                        return new DisplayMonitor(path.Monitor, name(path), null, null, "off");
                    }

                    var leader = active.Find(other => SamePlace(other, active[index], modes));
                    var cloned = leader.Monitor != path.Monitor;
                    return new DisplayMonitor(
                        path.Monitor,
                        name(path),
                        (int)mode.Width,
                        (int)mode.Height,
                        cloned ? "clone" : mode is { X: 0, Y: 0 } ? "primary" : "extend",
                        cloned ? leader.Monitor : null);
                }),
        ];
    }

    // null: der Monitor ist schon so eingestellt.
    public static (DisplayPath[] Paths, DisplayModeInfo[] Modes)? Change(
        IReadOnlyList<DisplayPath> paths,
        IReadOnlyList<DisplayModeInfo> modes,
        string id,
        string mode,
        string? cloneOf)
    {
        var active = ActivePaths(paths);
        List<DisplayModeInfo> changed = [.. modes];
        if (!paths.Any(path => path.TargetAvailable != 0 && path.Monitor == id))
        {
            throw new InvalidOperationException("This monitor is no longer connected.");
        }

        var index = active.FindIndex(path => path.Monitor == id);
        switch (mode)
        {
            case "off":
                if (index < 0)
                {
                    return null;
                }

                if (active.Count == 1)
                {
                    throw new InvalidOperationException("At least one monitor has to stay on.");
                }

                active.RemoveAt(index);
                break;

            case "primary":
                if (index < 0 || SourceModeOf(active[index], modes) is not { } own)
                {
                    throw new InvalidOperationException("Only a monitor that is on can be the main monitor.");
                }

                if (own is { X: 0, Y: 0 })
                {
                    return null;
                }

                Move(changed, own.X, own.Y);
                return ([.. active], [.. changed]);

            case "extend":
                if (index >= 0 && !active.Where((_, other) => other != index).Any(other => SamePlace(other, active[index], modes)))
                {
                    return null;
                }

                active.Add(WithoutModes(TakeSource(paths, active, id, index)));
                break;

            case "clone":
                var leader = active.Find(path => path.Monitor == cloneOf);
                if (cloneOf == id || leader.Monitor != cloneOf || SourceModeOf(leader, modes) is not { } picture)
                {
                    throw new InvalidOperationException("The monitor to duplicate has to be on.");
                }

                if (index >= 0 && SamePlace(leader, active[index], modes))
                {
                    return null;
                }

                var clone = Clone(TakeSource(paths, active, id, index), leader, picture, changed);
                if (clone.Source == leader.Source)
                {
                    // Ein Signal, das beide Monitore koennen, sucht Windows neu aus.
                    active[active.FindIndex(path => path.Monitor == cloneOf)] = leader with { TargetMode = DisplayPath.NoMode };
                }

                active.Add(clone);
                break;
        }

        // Fehlt jetzt der Hauptmonitor, rueckt der wichtigste uebrige nach.
        var places = active.Select(path => SourceModeOf(path, changed)).OfType<DisplayModeInfo>().ToList();
        if (places.Count > 0 && !places.Any(place => place is { X: 0, Y: 0 }))
        {
            Move(changed, places[0].X, places[0].Y);
        }

        return ([.. active], [.. changed]);
    }

    // Nur die Wege, ohne Modi: so sucht Windows die Anordnung heraus, die zuletzt mit diesen Monitoren galt.
    public static DisplayPath[] TopologyOnly(IReadOnlyList<DisplayPath> paths, IReadOnlyList<DisplayModeInfo> modes) =>
    [
        .. paths.Select((path, index) =>
        {
            var leader = paths.Take(index).ToList().FindIndex(other => SamePlace(other, path, modes));
            return WithoutModes(path, (ushort)(leader < 0 ? index : leader));
        }),
    ];

    private static List<DisplayPath> ActivePaths(IReadOnlyList<DisplayPath> paths) =>
        [.. paths.Where(path => path.IsActive && path.TargetAvailable != 0)];

    private static DisplayModeInfo? SourceModeOf(DisplayPath path, IReadOnlyList<DisplayModeInfo> modes) =>
        path.SourceModeIndex is >= 0 and var index && index < modes.Count && modes[index].InfoType == DisplayModeInfo.SourceType
            ? modes[index]
            : null;

    private static bool SamePlace(DisplayPath one, DisplayPath other, IReadOnlyList<DisplayModeInfo> modes) =>
        SourceModeOf(one, modes) is { } first && SourceModeOf(other, modes) is { } second
            ? (first.X, first.Y) == (second.X, second.Y)
            : one.Source == other.Source;

    private static void Move(List<DisplayModeInfo> modes, int x, int y)
    {
        foreach (ref var mode in CollectionsMarshal.AsSpan(modes))
        {
            if (mode.InfoType == DisplayModeInfo.SourceType)
            {
                mode.X -= x;
                mode.Y -= y;
            }
        }
    }

    // Nimmt den Monitor aus active heraus und liefert seinen Weg mit einem Ausschnitt, den kein anderer benutzt.
    private static DisplayPath TakeSource(IReadOnlyList<DisplayPath> paths, List<DisplayPath> active, string id, int index)
    {
        if (index >= 0)
        {
            var current = active[index];
            active.RemoveAt(index);
            if (active.All(path => path.Source != current.Source))
            {
                return current;
            }
        }

        foreach (var path in paths)
        {
            if (path.TargetAvailable != 0 && path.Monitor == id && active.All(other => other.Source != path.Source))
            {
                return WithoutModes(path) with { Flags = path.Flags | DisplayPath.Active };
            }
        }

        throw new NotSupportedException("The graphics card cannot drive another monitor.");
    }

    private static DisplayPath WithoutModes(DisplayPath path, ushort cloneGroup = ushort.MaxValue) => path with
    {
        // Eine Klongruppe kennen nur Wege mit VirtualMode.
        SourceMode = path.IsVirtual ? 0xFFFF0000 | cloneGroup : DisplayPath.NoMode,
        TargetMode = DisplayPath.NoMode,
    };

    private static DisplayPath Clone(DisplayPath path, DisplayPath leader, DisplayModeInfo picture, List<DisplayModeInfo> modes)
    {
        if (path.IsVirtual && leader.IsVirtual)
        {
            // Dieselbe Stelle und Aufloesung wie beim Vorbild; Windows skaliert auf den Monitor.
            var index = modes.FindIndex(mode =>
                mode.InfoType == DisplayModeInfo.SourceType && (mode.AdapterLow, mode.AdapterHigh, mode.Id) == path.Source);
            var mode = picture with { Id = path.SourceId, AdapterLow = path.SourceAdapterLow, AdapterHigh = path.SourceAdapterHigh };
            if (index < 0)
            {
                index = modes.Count;
                modes.Add(mode);
            }
            else
            {
                modes[index] = mode;
            }

            return path with { SourceMode = (uint)index << 16 | 0xFFFF, TargetMode = path.TargetMode | 0xFFFF };
        }

        if ((path.SourceAdapterLow, path.SourceAdapterHigh) != (leader.SourceAdapterLow, leader.SourceAdapterHigh))
        {
            throw new NotSupportedException("These monitors are on different graphics cards and cannot show the same picture.");
        }

        // Aeltere Treiber: beide Monitore haengen am selben Ausschnitt.
        return WithoutModes(path) with { SourceId = leader.SourceId };
    }
}
