using System.Runtime.InteropServices;
using YFRemote.Server.Services;

namespace YFRemote.Server.Tests.Services;

// Drei Monitore an einer Grafikkarte: A (Hauptmonitor) und B rechts daneben sind an, C ist aus.
[TestClass]
public sealed class DisplayTopologyTests
{
    private const string A = "0-7-10";
    private const string B = "0-7-20";
    private const string C = "0-7-30";

    [TestMethod]
    public void Structs_HaveTheSizeWindowsExpects()
    {
        Assert.AreEqual(72, Marshal.SizeOf<DisplayPath>());
        Assert.AreEqual(64, Marshal.SizeOf<DisplayModeInfo>());
    }

    [TestMethod]
    public void Describe_NamesEachMonitorOnce()
    {
        var (paths, modes) = Setup();

        var monitors = DisplayTopology.Describe(paths, modes, path => $"Monitor {path.TargetId}");

        Assert.AreSequenceEqual(
            [
                new DisplayMonitor(A, "Monitor 10", 2560, 1440, "primary"),
                new DisplayMonitor(B, "Monitor 20", 1920, 1080, "extend"),
                new DisplayMonitor(C, "Monitor 30", null, null, "off"),
            ],
            monitors);
    }

    // So meldet es der Windows-Rechner der CI: ein Treiber ohne VirtualMode, der Modus des Ziels zuerst.
    [TestMethod]
    public void Describe_ReadsAVirtualMachine()
    {
        DisplayPath path = new() { TargetId = 5, SourceMode = 0x1FFFF, TargetMode = 0xFFFF, TargetAvailable = 1, Flags = 1 };
        DisplayModeInfo[] modes = [new() { InfoType = 2, Id = 5 }, new() { InfoType = 1, Width = 1024, Height = 768 }];

        Assert.AreSequenceEqual(
            [new DisplayMonitor("0-0-5", "HyperVMonitor", 1024, 768, "primary")],
            DisplayTopology.Describe([path], modes, _ => "HyperVMonitor"));
    }

    [TestMethod]
    public void Extend_TurnsOnWithAFreeSourceAndKeepsTheOthers()
    {
        var (paths, modes) = Setup();

        var change = DisplayTopology.Change(paths, modes, C, "extend", null)!.Value;

        Assert.HasCount(3, change.Paths);
        Assert.AreEqual(paths[0], change.Paths[0]);
        Assert.AreEqual(paths[1], change.Paths[1]);
        var added = change.Paths[2];
        Assert.AreEqual(C, added.Monitor);
        Assert.AreEqual(2u, added.SourceId);
        Assert.IsTrue(added.IsActive);
        Assert.AreEqual(uint.MaxValue, added.SourceMode);
        Assert.AreEqual(uint.MaxValue, added.TargetMode);
        CollectionAssert.AreEqual(modes, change.Modes);

        // Fuer die Suche nach einer bekannten Anordnung: keine Modi, jeder in seiner eigenen Gruppe.
        var topology = DisplayTopology.TopologyOnly(change.Paths, change.Modes);
        CollectionAssert.AreEqual(new[] { 0xFFFF0000, 0xFFFF0001, 0xFFFF0002 }, topology.Select(path => path.SourceMode).ToArray());
        Assert.IsTrue(topology.All(path => path.TargetMode == uint.MaxValue));

        Assert.IsNull(DisplayTopology.Change(paths, modes, B, "extend", null));
    }

    [TestMethod]
    public void Clone_TakesPlaceAndResolutionOfTheOther()
    {
        var (paths, modes) = Setup();

        // C dupliziert B, nicht den Hauptmonitor.
        var change = DisplayTopology.Change(paths, modes, C, "clone", B)!.Value;
        var monitors = Describe(change);
        Assert.AreEqual(new DisplayMonitor(C, "", 1920, 1080, "clone", B), monitors[2]);
        Assert.AreEqual("primary", monitors[0].State);
        Assert.AreEqual("extend", monitors[1].State);
        Assert.AreEqual(2u, change.Modes[^1].Id);
        // Beide gehoeren zur selben Gruppe.
        CollectionAssert.AreEqual(
            new[] { 0xFFFF0000, 0xFFFF0001, 0xFFFF0001 },
            DisplayTopology.TopologyOnly(change.Paths, change.Modes).Select(path => path.SourceMode).ToArray());

        // Und wieder auseinander.
        var apart = DisplayTopology.Change(change.Paths, change.Modes, C, "extend", null)!.Value;
        Assert.AreEqual(uint.MaxValue, apart.Paths[^1].SourceMode);
        Assert.AreEqual(change.Paths[1], apart.Paths[1]);
        Assert.IsNull(DisplayTopology.Change(change.Paths, change.Modes, C, "clone", B));
    }

    [TestMethod]
    public void Clone_OfTheMainMonitorOntoAnother_LeavesAMainMonitor()
    {
        var (paths, modes) = Setup();

        var monitors = Describe(DisplayTopology.Change(paths, modes, A, "clone", B)!.Value);

        Assert.AreEqual(new DisplayMonitor(A, "", 1920, 1080, "clone", B), monitors[0]);
        Assert.AreEqual("primary", monitors[1].State);
    }

    [TestMethod]
    public void Clone_WithOlderDrivers_SharesTheSource()
    {
        var (paths, modes) = Setup(virtualMode: false);
        Assert.AreEqual("primary", DisplayTopology.Describe(paths, modes, _ => "")[0].State);

        var change = DisplayTopology.Change(paths, modes, C, "clone", B)!.Value;

        Assert.AreEqual(1u, change.Paths[^1].SourceId);
        Assert.AreEqual(uint.MaxValue, change.Paths[^1].SourceMode);
        Assert.AreEqual(B, change.Paths[1].Monitor);
        Assert.AreEqual(uint.MaxValue, change.Paths[1].TargetMode);
        Assert.AreEqual(paths[0], change.Paths[0]);

        paths = [.. paths.Select(path => path.TargetId == 30 ? path with { SourceAdapterLow = 8, TargetAdapterLow = 8 } : path)];
        Assert.ThrowsExactly<NotSupportedException>(() => DisplayTopology.Change(paths, modes, "0-8-30", "clone", B));
    }

    [TestMethod]
    public void Primary_MovesTheWholeDesktop()
    {
        var (paths, modes) = Setup();

        var change = DisplayTopology.Change(paths, modes, B, "primary", null)!.Value;

        Assert.AreEqual((-2560, -200), (change.Modes[0].X, change.Modes[0].Y));
        Assert.AreEqual((0, 0), (change.Modes[2].X, change.Modes[2].Y));
        // Kein Ausschnitt des Desktops, bleibt also unberuehrt.
        Assert.AreEqual(modes[1], change.Modes[1]);
        Assert.IsNull(DisplayTopology.Change(paths, modes, A, "primary", null));
        Assert.ThrowsExactly<InvalidOperationException>(() => DisplayTopology.Change(paths, modes, C, "primary", null));
    }

    [TestMethod]
    public void Off_PassesTheMainMonitorOnButNeverTurnsOffTheLast()
    {
        var (paths, modes) = Setup();

        var change = DisplayTopology.Change(paths, modes, A, "off", null)!.Value;

        Assert.HasCount(1, change.Paths);
        Assert.AreEqual("primary", DisplayTopology.Describe(change.Paths, change.Modes, _ => "").Single().State);
        Assert.IsNull(DisplayTopology.Change(paths, modes, C, "off", null));
        Assert.ThrowsExactly<InvalidOperationException>(() => DisplayTopology.Change(change.Paths, change.Modes, B, "off", null));
    }

    [TestMethod]
    public void Change_RefusesWhatIsNotThere()
    {
        var (paths, modes) = Setup();

        Assert.ThrowsExactly<InvalidOperationException>(() => DisplayTopology.Change(paths, modes, "0-7-99", "extend", null));
        Assert.ThrowsExactly<InvalidOperationException>(() => DisplayTopology.Change(paths, modes, A, "clone", C));
        Assert.ThrowsExactly<InvalidOperationException>(() => DisplayTopology.Change(paths, modes, A, "clone", A));
        // Alle Ausschnitte der Grafikkarte vergeben.
        var full = paths.Where(path => path.SourceId < 2).ToArray();
        Assert.ThrowsExactly<NotSupportedException>(() => DisplayTopology.Change(full, modes, C, "extend", null));
    }

    private static IReadOnlyList<DisplayMonitor> Describe((DisplayPath[] Paths, DisplayModeInfo[] Modes) change) =>
        DisplayTopology.Describe(change.Paths, change.Modes, _ => "");

    // Wie QueryDisplayConfig: erst die aktiven Wege, dann alle uebrigen Kombinationen, auch von Anschluessen
    // ohne Monitor (40).
    private static (DisplayPath[] Paths, DisplayModeInfo[] Modes) Setup(bool virtualMode = true)
    {
        var flags = virtualMode ? DisplayPath.VirtualMode : 0;
        DisplayPath Path(uint source, uint target) => new()
        {
            SourceAdapterLow = 7,
            SourceId = source,
            SourceMode = uint.MaxValue,
            TargetAdapterLow = 7,
            TargetId = target,
            TargetMode = uint.MaxValue,
            TargetAvailable = target == 40 ? 0 : 1,
            Flags = flags,
        };
        DisplayPath On(uint source, uint target, uint sourceMode, uint targetMode) => Path(source, target) with
        {
            SourceMode = sourceMode << 16 | 0xFFFF,
            TargetMode = targetMode << 16 | 0xFFFF,
            Flags = flags | DisplayPath.Active,
        };

        DisplayPath[] active = [On(0, 10, 0, 1), On(1, 20, 2, 3)];
        var others =
            from target in new uint[] { 10, 20, 30, 40 }
            from source in new uint[] { 0, 1, 2, 3 }
            where !active.Any(path => (path.SourceId, path.TargetId) == (source, target))
            select Path(source, target);
        return (
            [.. active, .. others],
            [
                new() { InfoType = 1, Id = 0, AdapterLow = 7, Width = 2560, Height = 1440 },
                new() { InfoType = 2, Id = 10, AdapterLow = 7, X = 5, Y = 6 },
                new() { InfoType = 1, Id = 1, AdapterLow = 7, Width = 1920, Height = 1080, X = 2560, Y = 200 },
                new() { InfoType = 2, Id = 20, AdapterLow = 7 },
            ]);
    }
}
