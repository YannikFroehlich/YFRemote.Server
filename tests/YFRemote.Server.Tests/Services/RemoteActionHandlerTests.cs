using Microsoft.Extensions.Logging.Abstractions;
using YFRemote.Server.Models;
using YFRemote.Server.Services;
using YFRemote.Server.WebSockets;

namespace YFRemote.Server.Tests.Services;

[TestClass]
public sealed class RemoteActionHandlerTests
{
    [TestMethod]
    public void Handle_Redo_UsesCtrlShiftZForCreativeAppsAndCtrlYOtherwise()
    {
        CollectionAssert.AreEqual(new[] { "CTRL", "SHIFT", "Z" }, RemoteActionHandler.RedoShortcutForApp("Krita"));
        CollectionAssert.AreEqual(new[] { "CTRL", "SHIFT", "Z" }, RemoteActionHandler.RedoShortcutForApp("Adobe Photoshop 2025"));
        CollectionAssert.AreEqual(new[] { "CTRL", "SHIFT", "Z" }, RemoteActionHandler.RedoShortcutForApp("Blender"));
        CollectionAssert.AreEqual(new[] { "CTRL", "Y" }, RemoteActionHandler.RedoShortcutForApp("Paint"));
        CollectionAssert.AreEqual(new[] { "CTRL", "Y" }, RemoteActionHandler.RedoShortcutForApp(null));

        var input = new RecordingInputService();
        var handler = new RemoteActionHandler(
            input,
            new RecordingMouseService(),
            new RecordingPowerService(),
            NullLogger<RemoteActionHandler>.Instance,
            windows: new StubForegroundWindowService("Krita"));

        var response = handler.Handle(new RemoteActionRequest { Type = "redo" });
        Assert.IsTrue(response.Success);
        CollectionAssert.AreEqual(new[] { "CTRL", "SHIFT", "Z" }, input.LastHotkey!.ToArray());
    }

    private sealed class StubForegroundWindowService(string? app) : IWindowService
    {
        public IReadOnlyList<OpenWindow> ListWindows() => [];

        public bool TryApply(string id, WindowCommand command) => false;

        public string? GetForegroundApp() => app;
    }

    [TestMethod]
    public void Handle_Touch_AppliesPointsAndLiftsThemWhenTheConnectionEnds()
    {
        var touch = new RecordingTouchService();
        var handler = new RemoteActionHandler(
            new RecordingInputService(),
            new RecordingMouseService(),
            new RecordingPowerService(),
            NullLogger<RemoteActionHandler>.Instance,
            touch: touch);
        var session = new RemoteActionSession();

        var response = handler.Handle(
            new RemoteActionRequest { Type = "touch", Monitor = @"\\.\DISPLAY1", Points = [new TouchPoint(0, 0.5, 0.25), new TouchPoint(1, 0.1, 0.9)] },
            session);

        Assert.IsTrue(response.Success);
        Assert.AreEqual("0:0.5,0.25 1:0.1,0.9 @\\\\.\\DISPLAY1", touch.Calls.Single());

        session.Dispose();

        Assert.AreEqual(" @\\\\.\\DISPLAY1", touch.Calls[^1]);
    }

    [TestMethod]
    public void Handle_Touch_RejectsBadPointsAndMediaOnly()
    {
        var touch = new RecordingTouchService();
        var handler = new RemoteActionHandler(
            new RecordingInputService(),
            new RecordingMouseService(),
            new RecordingPowerService(),
            NullLogger<RemoteActionHandler>.Instance,
            touch: touch);

        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "touch", Points = [new TouchPoint(0, 1.5, 0)] }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "touch", Points = [new TouchPoint(10, 0, 0)] }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "touch", Points = [new TouchPoint(2, 0, 0), new TouchPoint(2, 1, 1)] }).Success);
        Assert.IsFalse(handler.Handle(
            new RemoteActionRequest { Type = "touch", Points = [new TouchPoint(0, 0, 0)] },
            new RemoteActionSession { Permissions = DevicePermissions.Media }).Success);
        Assert.IsEmpty(touch.Calls);

        var unsupported = new RemoteActionHandler(new RecordingInputService(), new RecordingMouseService(), new RecordingPowerService(), NullLogger<RemoteActionHandler>.Instance);
        Assert.IsFalse(unsupported.Handle(new RemoteActionRequest { Type = "touch", Points = [] }).Success);
    }

    [TestMethod]
    public void Handle_Pen_AppliesStateAndTakesThePenAwayWhenTheConnectionEnds()
    {
        var touch = new RecordingTouchService();
        var handler = new RemoteActionHandler(
            new RecordingInputService(),
            new RecordingMouseService(),
            new RecordingPowerService(),
            NullLogger<RemoteActionHandler>.Instance,
            touch: touch);
        var session = new RemoteActionSession();

        var response = handler.Handle(
            new RemoteActionRequest { Type = "pen", Monitor = "M", Pen = new PenState(0.5, 0.25, 0.75, -30, 45, Contact: true, Barrel: true) },
            session);

        Assert.IsTrue(response.Success, response.Error);
        Assert.AreEqual("pen 0.5,0.25 p0.75 t-30,45 contact barrel @M", touch.Calls.Single());

        session.Dispose();

        Assert.AreEqual("pen - @M", touch.Calls[^1]);
    }

    [TestMethod]
    public void Handle_Pen_RejectsBadStateMediaOnlyAndMissingTouch()
    {
        var touch = new RecordingTouchService();
        var handler = new RemoteActionHandler(
            new RecordingInputService(),
            new RecordingMouseService(),
            new RecordingPowerService(),
            NullLogger<RemoteActionHandler>.Instance,
            touch: touch);

        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "pen", Pen = new PenState(1.5, 0) }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "pen", Pen = new PenState(0, 0, Pressure: 2) }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "pen", Pen = new PenState(0, 0, TiltX: 91) }).Success);
        Assert.IsFalse(handler.Handle(
            new RemoteActionRequest { Type = "pen", Pen = new PenState(0, 0) },
            new RemoteActionSession { Permissions = DevicePermissions.Media }).Success);
        Assert.IsEmpty(touch.Calls);

        var unsupported = new RemoteActionHandler(new RecordingInputService(), new RecordingMouseService(), new RecordingPowerService(), NullLogger<RemoteActionHandler>.Instance);
        Assert.IsFalse(unsupported.Handle(new RemoteActionRequest { Type = "pen" }).Success);
    }

    [TestMethod]
    public void Handle_PenBatch_AppliesPointsInOrderAndRejectsInvalidOrOversizedBatch()
    {
        var touch = new RecordingTouchService();
        var handler = new RemoteActionHandler(
            new RecordingInputService(),
            new RecordingMouseService(),
            new RecordingPowerService(),
            NullLogger<RemoteActionHandler>.Instance,
            touch: touch);
        var session = new RemoteActionSession();

        var response = handler.Handle(
            new RemoteActionRequest
            {
                Type = "pen",
                Monitor = "M",
                PenPoints =
                [
                    new PenState(0.1, 0.2, 0.5, -10, 15, Contact: true),
                    new PenState(0.3, 0.4, 0.8, -5, 20, Contact: true, Eraser: true),
                ],
            },
            session);

        Assert.IsTrue(response.Success, response.Error);
        CollectionAssert.AreEqual(
            new[]
            {
                "pen 0.1,0.2 p0.5 t-10,15 contact @M",
                "pen 0.3,0.4 p0.8 t-5,20 contact eraser @M",
            },
            touch.Calls);

        session.Dispose();
        Assert.AreEqual("pen - @M", touch.Calls[^1]);

        touch.Calls.Clear();
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "pen", PenPoints = [] }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest
        {
            Type = "pen",
            PenPoints = Enumerable.Repeat(new PenState(0.5, 0.5, 0.5, Contact: true), 33).ToArray(),
        }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest
        {
            Type = "pen",
            PenPoints = [new PenState(0.5, 0.5, 0.5), new PenState(1.2, 0.5, 0.5)],
        }).Success);
        Assert.IsEmpty(touch.Calls);
    }

    private sealed class RecordingTouchService : ITouchService
    {
        public List<string> Calls { get; } = [];

        public void Apply(IReadOnlyList<TouchPoint> points, string? monitor) =>
            Calls.Add(string.Join(" ", points.Select(point => FormattableString.Invariant($"{point.Id}:{point.X},{point.Y}"))) + " @" + monitor);

        public void ApplyPen(PenState? pen, string? monitor) =>
            Calls.Add(pen is null
                ? "pen - @" + monitor
                : FormattableString.Invariant($"pen {pen.X},{pen.Y} p{pen.Pressure} t{pen.TiltX},{pen.TiltY}")
                    + (pen.Contact ? " contact" : "") + (pen.Barrel ? " barrel" : "") + (pen.Eraser ? " eraser" : "") + " @" + monitor);
    }

    [TestMethod]
    public void Handle_SuccessfulAction_EchoesRequestId()
    {
        var inputService = new RecordingInputService();
        var handler = CreateHandler(inputService);

        var response = handler.Handle(new RemoteActionRequest
        {
            RequestId = "macro-1",
            Type = "key",
            Keys = ["ENTER"]
        });

        Assert.IsTrue(response.Success, response.Error);
        Assert.AreEqual("macro-1", response.RequestId);
        Assert.AreEqual("ENTER", inputService.PressedKey);
    }

    [TestMethod]
    public void Handle_RejectedAction_EchoesRequestId()
    {
        var handler = CreateHandler(new RecordingInputService());

        var response = handler.Handle(new RemoteActionRequest
        {
            RequestId = "macro-2",
            Type = "key",
            Keys = []
        });

        Assert.IsFalse(response.Success);
        Assert.AreEqual("macro-2", response.RequestId);
        Assert.AreEqual("Action 'key' requires exactly one key.", response.Error);
    }

    [TestMethod]
    public void Handle_MouseDown_ForwardsButtonToMouseService()
    {
        var mouseService = new RecordingMouseService();
        var handler = CreateHandler(mouseService: mouseService);

        var response = handler.Handle(new RemoteActionRequest { Type = "mouseDown", Button = "left" });

        Assert.IsTrue(response.Success, response.Error);
        Assert.AreEqual("left", mouseService.LastButtonDown);
    }

    [TestMethod]
    public void Handle_MouseUp_ForwardsButtonToMouseService()
    {
        var mouseService = new RecordingMouseService();
        var handler = CreateHandler(mouseService: mouseService);

        var response = handler.Handle(new RemoteActionRequest { Type = "mouseUp", Button = "right" });

        Assert.IsTrue(response.Success, response.Error);
        Assert.AreEqual("right", mouseService.LastButtonUp);
    }

    [TestMethod]
    public void Handle_ScreenClick_MovesToPositionThenClicks()
    {
        var mouseService = new RecordingMouseService();
        var handler = CreateHandler(mouseService: mouseService);

        var response = handler.Handle(new RemoteActionRequest { Type = "screenClick", X = 0.25, Y = 1, Button = "right" });

        Assert.IsTrue(response.Success, response.Error);
        CollectionAssert.AreEqual(new[] { "moveTo 0.25,1", "click right" }, mouseService.Calls);
    }

    [TestMethod]
    public void SessionEnd_ReleasesOnlyMouseButtonsStillHeld()
    {
        var mouseService = new RecordingMouseService();
        var handler = CreateHandler(mouseService: mouseService);
        using var session = new RemoteActionSession();

        handler.Handle(new RemoteActionRequest { Type = "mouseDown", Button = "left" }, session);
        handler.Handle(new RemoteActionRequest { Type = "mouseDown", Button = "right" }, session);
        handler.Handle(new RemoteActionRequest { Type = "mouseUp", Button = "right" }, session);
        Assert.AreEqual("right", mouseService.LastButtonUp);

        session.Dispose();
        Assert.AreEqual("left", mouseService.LastButtonUp);

        mouseService.LastButtonUp = null;
        session.Dispose();
        Assert.IsNull(mouseService.LastButtonUp);
    }

    [TestMethod]
    public void Handle_ScreenMove_MovesWithoutClickingAndChecksTheRange()
    {
        var mouseService = new RecordingMouseService();
        var handler = CreateHandler(mouseService: mouseService);

        var moved = handler.Handle(new RemoteActionRequest { Type = "screenMove", X = 0.25, Y = 0.5 });
        var outside = handler.Handle(new RemoteActionRequest { Type = "screenMove", X = -0.1, Y = 0.5 });
        var missing = handler.Handle(new RemoteActionRequest { Type = "screenMove", X = 0.1 });

        Assert.IsTrue(moved.Success, moved.Error);
        Assert.IsFalse(outside.Success);
        Assert.IsFalse(missing.Success);
        CollectionAssert.AreEqual(new[] { "moveTo 0.25,0.5" }, mouseService.Calls);
    }

    [TestMethod]
    public void Handle_ScreenClick_PassesTheChosenMonitor()
    {
        var mouseService = new RecordingMouseService();
        var handler = CreateHandler(mouseService: mouseService);

        var response = handler.Handle(new RemoteActionRequest { Type = "screenClick", X = 0.5, Y = 0.5, Button = "left", Monitor = @"\\.\DISPLAY2" });

        Assert.IsTrue(response.Success, response.Error);
        CollectionAssert.AreEqual(new[] { @"moveTo 0.5,0.5 \\.\DISPLAY2", "click left" }, mouseService.Calls);
    }

    [TestMethod]
    public void Handle_ScreenClick_OutsideScreenOrMiddleButton_FailsWithoutMoving()
    {
        var mouseService = new RecordingMouseService();
        var handler = CreateHandler(mouseService: mouseService);

        var outside = handler.Handle(new RemoteActionRequest { Type = "screenClick", X = 1.5, Y = 0, Button = "left" });
        var middle = handler.Handle(new RemoteActionRequest { Type = "screenClick", X = 0, Y = 0, Button = "middle" });
        var missing = handler.Handle(new RemoteActionRequest { Type = "screenClick", Button = "left" });

        Assert.IsFalse(outside.Success);
        Assert.IsFalse(middle.Success);
        Assert.IsFalse(missing.Success);
        Assert.AreEqual(0, mouseService.Calls.Count);
    }

    [TestMethod]
    public void Handle_MouseDown_UnsupportedButton_Fails()
    {
        var handler = CreateHandler();

        var response = handler.Handle(new RemoteActionRequest { Type = "mouseDown", Button = "scroll" });

        Assert.IsFalse(response.Success);
        Assert.AreEqual("Unsupported mouse button: scroll", response.Error);
    }

    [TestMethod]
    public void Handle_MouseScroll_Vertical_ForwardsDeltaToMouseService()
    {
        var mouseService = new RecordingMouseService();
        var handler = CreateHandler(mouseService: mouseService);

        var response = handler.Handle(new RemoteActionRequest { Type = "mouseScroll", Delta = 120 });

        Assert.IsTrue(response.Success, response.Error);
        Assert.AreEqual(120, mouseService.LastScrollDelta);
        Assert.IsNull(mouseService.LastHorizontalScrollDelta);
    }

    [TestMethod]
    public void Handle_MouseZoom_ScrollsWithCtrlHeld()
    {
        var input = new Integration.FakeInputService();
        var handler = new RemoteActionHandler(input, input, new RecordingPowerService(), NullLogger<RemoteActionHandler>.Instance);

        Assert.IsTrue(handler.Handle(new RemoteActionRequest { Type = "mouseZoom", Delta = -120 }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "mouseZoom" }).Success);

        CollectionAssert.AreEqual(new[] { "keyDown CTRL", "scroll -120", "keyUp CTRL" }, input.Calls.ToArray());
    }

    [TestMethod]
    public void Handle_MouseScroll_Horizontal_ForwardsDeltaXToMouseService()
    {
        var mouseService = new RecordingMouseService();
        var handler = CreateHandler(mouseService: mouseService);

        var response = handler.Handle(new RemoteActionRequest { Type = "mouseScroll", DeltaX = -90 });

        Assert.IsTrue(response.Success, response.Error);
        Assert.AreEqual(-90, mouseService.LastHorizontalScrollDelta);
        Assert.IsNull(mouseService.LastScrollDelta);
    }

    [TestMethod]
    public void Handle_MouseScroll_VerticalAndHorizontal_ForwardsBothToMouseService()
    {
        var mouseService = new RecordingMouseService();
        var handler = CreateHandler(mouseService: mouseService);

        var response = handler.Handle(new RemoteActionRequest { Type = "mouseScroll", Delta = 30, DeltaX = -30 });

        Assert.IsTrue(response.Success, response.Error);
        Assert.AreEqual(30, mouseService.LastScrollDelta);
        Assert.AreEqual(-30, mouseService.LastHorizontalScrollDelta);
    }

    [TestMethod]
    public void Handle_MouseScroll_NeitherDeltaNorDeltaX_Fails()
    {
        var handler = CreateHandler();

        var response = handler.Handle(new RemoteActionRequest { Type = "mouseScroll" });

        Assert.IsFalse(response.Success);
        Assert.AreEqual("Action 'mouseScroll' requires delta or deltaX.", response.Error);
    }

    [TestMethod]
    public void Handle_MouseScroll_DeltaXOutOfRange_Fails()
    {
        var handler = CreateHandler();

        var response = handler.Handle(new RemoteActionRequest { Type = "mouseScroll", DeltaX = 1201 });

        Assert.IsFalse(response.Success);
        Assert.AreEqual("deltaX must be between -1200 and 1200.", response.Error);
    }

    [TestMethod]
    [DataRow("shutdown")]
    [DataRow("restart")]
    [DataRow("sleep")]
    [DataRow("lock")]
    [DataRow("displayOff")]
    public void Handle_PowerAction_ForwardsToPowerService(string type)
    {
        var powerService = new RecordingPowerService();
        var handler = CreateHandler(powerService: powerService);

        var response = handler.Handle(new RemoteActionRequest { Type = type });

        Assert.IsTrue(response.Success, response.Error);
        Assert.AreEqual(type, powerService.LastAction);
    }

    [TestMethod]
    public void Handle_UnsupportedPowerAction_ReturnsItsMessage()
    {
        var handler = CreateHandler(powerService: new ThrowingPowerService());

        var response = handler.Handle(new RemoteActionRequest { Type = "displayOff" });

        Assert.IsFalse(response.Success);
        Assert.AreEqual("not here", response.Error);
    }

    [TestMethod]
    public void Handle_InputBlockedBySecureDesktop_ReturnsItsMessage()
    {
        var handler = CreateHandler(new BlockedInputService());

        var response = handler.Handle(new RemoteActionRequest { Type = "key", Keys = ["UP"] });

        Assert.IsFalse(response.Success);
        Assert.AreEqual("Input is blocked by a secure desktop (UAC prompt or lock screen).", response.Error);
    }

    [TestMethod]
    public void Handle_Volume_ForwardsToVolumeService()
    {
        var volumeService = new RecordingVolumeService();
        var handler = CreateHandler(volumeService: volumeService);

        var response = handler.Handle(new RemoteActionRequest { Type = "volume", Volume = 42 });

        Assert.IsTrue(response.Success, response.Error);
        Assert.AreEqual(42, volumeService.LastVolume);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(-1)]
    [DataRow(101)]
    public void Handle_Volume_OutOfRange_Fails(int? volume)
    {
        var volumeService = new RecordingVolumeService();
        var handler = CreateHandler(volumeService: volumeService);

        var response = handler.Handle(new RemoteActionRequest { Type = "volume", Volume = volume });

        Assert.IsFalse(response.Success);
        Assert.AreEqual("Action 'volume' requires volume between 0 and 100.", response.Error);
        Assert.IsNull(volumeService.LastVolume);
    }

    [TestMethod]
    [DataRow("VOLUME_MUTE", true, null)]
    [DataRow("VOLUME_UP", true, null)]
    [DataRow("VOLUME_DOWN", false, "VOLUME_DOWN")]
    public void Handle_VolumeKey_GoesToMixerWhenItTakesOver(string key, bool mixerHandlesKey, string? expectedPressedKey)
    {
        var inputService = new RecordingInputService();
        var volumeService = new RecordingVolumeService(mixerHandlesKey);
        var handler = CreateHandler(inputService, volumeService: volumeService);

        var response = handler.Handle(new RemoteActionRequest { Type = "key", Keys = [key.ToLowerInvariant()] });

        Assert.IsTrue(response.Success, response.Error);
        Assert.AreEqual(key, volumeService.LastVolumeKey);
        Assert.AreEqual(expectedPressedKey, inputService.PressedKey);
    }

    [TestMethod]
    [DataRow(0d)]
    [DataRow(83.5d)]
    [DataRow(86400d)]
    public void Handle_MediaSeek_ForwardsPosition(double position)
    {
        var media = new RecordingMediaControl();
        var handler = CreateHandler(mediaControl: media);

        var response = handler.Handle(new RemoteActionRequest { Type = "mediaSeek", Position = position });

        Assert.IsTrue(response.Success, response.Error);
        Assert.AreEqual(position, media.LastSeek);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(-1d)]
    [DataRow(86401d)]
    [DataRow(double.NaN)]
    public void Handle_MediaSeek_OutOfRange_Fails(double? position)
    {
        var media = new RecordingMediaControl();
        var handler = CreateHandler(mediaControl: media);

        var response = handler.Handle(new RemoteActionRequest { Type = "mediaSeek", Position = position });

        Assert.IsFalse(response.Success);
        Assert.IsNull(media.LastSeek);
    }

    [TestMethod]
    [DataRow("1234", 40, null)]
    [DataRow("system", null, true)]
    [DataRow("7", 0, false)]
    public void Handle_AppVolume_ForwardsChange(string id, int? volume, bool? muted)
    {
        var apps = new RecordingAppVolumeService();
        var handler = CreateHandler(appVolumes: apps);

        var response = handler.Handle(new RemoteActionRequest { Type = "appVolume", Id = id, Volume = volume, Muted = muted });

        Assert.IsTrue(response.Success, response.Error);
        Assert.AreEqual((id, volume, muted), apps.LastChange);
    }

    [TestMethod]
    [DataRow(null, 40, null)]
    [DataRow("--help", 40, null)]
    [DataRow("12 34", 40, null)]
    [DataRow("1234", null, null)]
    [DataRow("1234", 101, null)]
    [DataRow("1234", -1, null)]
    public void Handle_AppVolume_RejectsInvalidRequest(string? id, int? volume, bool? muted)
    {
        var apps = new RecordingAppVolumeService();
        var handler = CreateHandler(appVolumes: apps);

        var response = handler.Handle(new RemoteActionRequest { Type = "appVolume", Id = id, Volume = volume, Muted = muted });

        Assert.IsFalse(response.Success);
        Assert.IsNull(apps.LastChange);
    }

    [TestMethod]
    public void Handle_AppVolumeByName_SetsEveryMatchAndTogglesMute()
    {
        var apps = new RecordingAppVolumeService(
            new AppVolume("10", "Firefox", 100, true),
            new AppVolume("11", "firefox", 80, false),
            new AppVolume("12", "Spotify", 50, true));
        var handler = CreateHandler(appVolumes: apps);

        var toggled = handler.Handle(new RemoteActionRequest { Type = "appVolume", Name = " Firefox " });
        var volume = handler.Handle(new RemoteActionRequest { Type = "appVolume", Name = "Spotify", Volume = 30 });

        Assert.IsTrue(toggled.Success, toggled.Error);
        Assert.IsTrue(volume.Success, volume.Error);
        CollectionAssert.AreEqual(
            new (string, int?, bool?)[] { ("10", null, true), ("11", null, true), ("12", 30, null) },
            apps.Changes);
    }

    [TestMethod]
    [DataRow("Discord")]
    [DataRow("")]
    public void Handle_AppVolumeByName_RejectsUnknownName(string name)
    {
        var apps = new RecordingAppVolumeService(new AppVolume("12", "Spotify", 50, false));
        var handler = CreateHandler(appVolumes: apps);

        var response = handler.Handle(new RemoteActionRequest { Type = "appVolume", Name = name, Muted = true });

        Assert.IsFalse(response.Success);
        Assert.IsNull(apps.LastChange);
    }

    [TestMethod]
    [DataRow("{0.0.0.00000000}.{speakers}", true)]
    [DataRow("{0.0.0.00000000}.{other}", false)]
    [DataRow(null, false)]
    public void Handle_AudioOutput_OnlyAcceptsListedDevice(string? id, bool accepted)
    {
        var apps = new RecordingAppVolumeService();
        var handler = CreateHandler(appVolumes: apps);

        var response = handler.Handle(new RemoteActionRequest { Type = "audioOutput", Id = id });

        Assert.AreEqual(accepted, response.Success);
        Assert.AreEqual(accepted ? id : null, apps.Output);
    }

    [TestMethod]
    [DataRow(" lautsprecher ", true)]
    [DataRow("Kopfhörer", false)]
    [DataRow("", false)]
    public void Handle_AudioOutputByName_OnlyAcceptsListedDevice(string name, bool accepted)
    {
        var apps = new RecordingAppVolumeService();
        var handler = CreateHandler(appVolumes: apps);

        var response = handler.Handle(new RemoteActionRequest { Type = "audioOutput", Name = name });

        Assert.AreEqual(accepted, response.Success);
        Assert.AreEqual(accepted ? "{0.0.0.00000000}.{speakers}" : null, apps.Output);
    }

    [TestMethod]
    [DataRow(" spotify ", true)]
    [DataRow("Notepad", false)]
    [DataRow("", false)]
    [DataRow(null, false)]
    public void Handle_LaunchApp_OnlyStartsListedApp(string? name, bool accepted)
    {
        var launcher = new RecordingAppLauncher("Spotify");
        var handler = CreateHandler(appLauncher: launcher);

        var response = handler.Handle(new RemoteActionRequest { Type = "launch", Name = name });

        Assert.AreEqual(accepted, response.Success);
        Assert.AreEqual(accepted ? "Spotify" : null, launcher.Launched);
    }

    [TestMethod]
    [DataRow("key", "ENTER", DevicePermissions.Input)]
    [DataRow("key", "VOLUME_UP", DevicePermissions.Media)]
    [DataRow("mouseMove", null, DevicePermissions.Input)]
    [DataRow("screenCursor", null, DevicePermissions.Screen)]
    [DataRow("clipboardSync", null, DevicePermissions.Clipboard)]
    [DataRow("phoneNotification", null, DevicePermissions.Notifications)]
    [DataRow("phoneReplyResult", null, DevicePermissions.Notifications)]
    [DataRow("launch", null, DevicePermissions.System)]
    [DataRow("obsStream", null, DevicePermissions.System)]
    [DataRow("unbekannt", null, DevicePermissions.All)]
    public void Handle_NeedsExactlyThePermissionOfTheAction(string type, string? key, DevicePermissions required)
    {
        var handler = CreateHandler();
        var request = new RemoteActionRequest { Type = type, Keys = key is null ? null : [key], DeltaX = 1, DeltaY = 1, Enabled = true };
        using var none = new RemoteActionSession { Permissions = DevicePermissions.None };
        using var granted = new RemoteActionSession { Permissions = required };
        using var others = new RemoteActionSession { Permissions = DevicePermissions.All & ~required };

        Assert.AreEqual(RemoteActionHandler.NotAllowedError, handler.Handle(request, none).Error);
        Assert.AreEqual(RemoteActionHandler.NotAllowedError, handler.Handle(request, others).Error);
        Assert.AreNotEqual(RemoteActionHandler.NotAllowedError, handler.Handle(request, granted).Error);
    }

    [TestMethod]
    [DataRow("key", "MEDIA_PLAY_PAUSE", true)]
    [DataRow("key", "VOLUME_UP", true)]
    [DataRow("key", "ENTER", false)]
    [DataRow("hotkey", "CTRL", false)]
    [DataRow("mouseMove", null, false)]
    [DataRow("text", null, false)]
    [DataRow("shutdown", null, false)]
    [DataRow("launch", null, false)]
    [DataRow("clipboardSync", null, false)]
    public void Handle_MediaOnlySession_AllowsOnlyMediaActions(string type, string? key, bool allowed)
    {
        var powerService = new RecordingPowerService();
        var launcher = new RecordingAppLauncher("Spotify");
        var handler = CreateHandler(powerService: powerService, appLauncher: launcher);
        using var session = new RemoteActionSession { Permissions = DevicePermissions.Media };

        var response = handler.Handle(
            new RemoteActionRequest
            {
                Type = type,
                Keys = key is null ? null : [key],
                Text = "x",
                DeltaX = 1,
                DeltaY = 1,
                Name = "Spotify",
                Enabled = true,
                RequestId = "r1"
            },
            session);

        if (allowed)
        {
            Assert.IsTrue(response.Success, response.Error);
            return;
        }

        Assert.AreEqual("Not allowed for this device.", response.Error);
        Assert.AreEqual("r1", response.RequestId);
        Assert.IsNull(launcher.Launched);
        Assert.IsNull(powerService.LastAction);
    }

    [TestMethod]
    public void Handle_PhoneNotification_RaisesTrayEventAndValidates()
    {
        var notifier = new ClipboardReadNotifier();
        PhoneNotification? received = null;
        notifier.PhoneNotificationReceived += n => received = n;
        var handler = new RemoteActionHandler(
            new RecordingInputService(),
            new RecordingMouseService(),
            new RecordingPowerService(),
            NullLogger<RemoteActionHandler>.Instance,
            clipboardReadNotifier: notifier);
        using var session = new RemoteActionSession { DeviceName = "Handy" };

        var ok = handler.Handle(
            new RemoteActionRequest { Type = "phoneNotification", Name = " WhatsApp ", Title = "Anna", Text = "Hallo" },
            session);
        Assert.IsTrue(ok.Success, ok.Error);
        Assert.AreEqual(new PhoneNotification("Handy", "WhatsApp", "Anna", "Hallo"), received);

        received = null;
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "phoneNotification", Name = "" }, session).Success);
        Assert.IsFalse(handler.Handle(
            new RemoteActionRequest { Type = "phoneNotification", Name = "App", Text = new string('x', 1001) },
            session).Success);
        Assert.IsNull(received);

        using var mediaOnly = new RemoteActionSession { DeviceName = "Handy", Permissions = DevicePermissions.Media };
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "phoneNotification", Name = "App" }, mediaOnly).Success);
        Assert.IsNull(received);
    }

    [TestMethod]
    public void Handle_NotifyDevices_PassesTheTextOnAndNeedsNoReceiver()
    {
        var registry = new WebSocketConnectionRegistry();
        var handler = new RemoteActionHandler(
            new RecordingInputService(),
            new RecordingMouseService(),
            new RecordingPowerService(),
            NullLogger<RemoteActionHandler>.Instance,
            connectionRegistry: registry);
        var action = new RemoteActionRequest { Type = "notifyDevices", Text = " Fertig " };
        Assert.IsTrue(handler.Handle(action).Success);

        PcNotificationMessage? received = null;
        registry.NotifyRequested += message => received = message;
        Assert.IsTrue(handler.Handle(action).Success);
        Assert.AreEqual(new PcNotificationMessage(0, "YFRemote", "", "Fertig"), received);

        received = null;
        Assert.IsFalse(handler.Handle(action with { Text = " " }).Success);
        Assert.IsFalse(handler.Handle(action with { Text = new string('x', 501) }).Success);
        using var mediaOnly = new RemoteActionSession { DeviceName = "Handy", Permissions = DevicePermissions.Media };
        Assert.IsFalse(handler.Handle(action, mediaOnly).Success);
        Assert.IsNull(received);
    }

    [TestMethod]
    public void Handle_PhoneStatusAndRemoval_ReachRegistryAndTray()
    {
        var notifier = new ClipboardReadNotifier();
        var registry = new WebSocketConnectionRegistry();
        var deviceId = Guid.NewGuid();
        (Guid, string)? removed = null;
        notifier.PhoneNotificationRemoved += (device, id) => removed = (device, id);
        PhoneNotification? received = null;
        notifier.PhoneNotificationReceived += n => received = n;
        var handler = new RemoteActionHandler(
            new RecordingInputService(),
            new RecordingMouseService(),
            new RecordingPowerService(),
            NullLogger<RemoteActionHandler>.Instance,
            clipboardReadNotifier: notifier,
            connectionRegistry: registry);
        using var session = new RemoteActionSession { DeviceName = "Handy", DeviceId = deviceId };
        using var cts = new CancellationTokenSource();
        var registration = registry.Register(deviceId, cts);

        Assert.IsTrue(handler.Handle(new RemoteActionRequest { Type = "phoneStatus", BatteryLevel = 80, Charging = true }, session).Success);
        Assert.AreEqual(new PhoneStatus(80, true), registry.GetPhoneStatus(deviceId));
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "phoneStatus", BatteryLevel = 101, Charging = true }, session).Success);

        Assert.IsTrue(handler.Handle(
            new RemoteActionRequest { Type = "phoneNotification", Name = "App", Id = "1a2b", Title = "T" }, session).Success);
        Assert.AreEqual(deviceId, received?.DeviceId);
        Assert.AreEqual("1a2b", received?.Id);
        Assert.IsFalse(received?.CanReply);
        Assert.IsTrue(handler.Handle(
            new RemoteActionRequest { Type = "phoneNotification", Name = "App", Id = "1a2b", CanReply = true }, session).Success);
        Assert.IsTrue(received?.CanReply);
        Assert.IsTrue(handler.Handle(
            new RemoteActionRequest { Type = "phoneNotification", Name = "App", Id = "not hex!", CanReply = true }, session).Success);
        Assert.IsNull(received?.Id);
        Assert.IsFalse(received?.CanReply);

        var fakePng = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x01, 0x02 };
        Assert.IsTrue(handler.Handle(
            new RemoteActionRequest { Type = "phoneNotification", Name = "WhatsApp", Title = "Hi", Icon = Convert.ToBase64String(fakePng) }, session).Success);
        CollectionAssert.AreEqual(fakePng, received?.IconPng);

        // Ungueltiges Base64 oder Nicht-PNG wird ignoriert, die Benachrichtigung selbst kommt aber trotzdem durch.
        Assert.IsTrue(handler.Handle(
            new RemoteActionRequest { Type = "phoneNotification", Name = "WhatsApp", Title = "Hi", Icon = "not-base64!!!" }, session).Success);
        Assert.IsNull(received?.IconPng);
        Assert.IsTrue(handler.Handle(
            new RemoteActionRequest { Type = "phoneNotification", Name = "WhatsApp", Title = "Hi", Icon = Convert.ToBase64String("not a png"u8.ToArray()) }, session).Success);
        Assert.IsNull(received?.IconPng);
        var tooLarge = new byte[33 * 1024];
        fakePng.CopyTo(tooLarge, 0);
        Assert.IsTrue(handler.Handle(
            new RemoteActionRequest { Type = "phoneNotification", Name = "WhatsApp", Title = "Hi", Icon = Convert.ToBase64String(tooLarge) }, session).Success);
        Assert.IsNull(received?.IconPng);

        Assert.IsTrue(handler.Handle(new RemoteActionRequest { Type = "phoneNotificationRemoved", Id = "1a2b" }, session).Success);
        Assert.AreEqual((deviceId, "1a2b"), removed);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "phoneNotificationRemoved" }, session).Success);

        registration.Dispose();
        Assert.IsNull(registry.GetPhoneStatus(deviceId));
    }

    [TestMethod]
    [DataRow("131072", true)]
    [DataRow("4711", false)]
    [DataRow("-1", false)]
    [DataRow("0x20000", false)]
    [DataRow(null, false)]
    public void Handle_FocusWindow_OnlyFocusesListedWindow(string? id, bool accepted)
    {
        var windows = new RecordingWindowService();
        var handler = CreateHandler(windows: windows);

        var response = handler.Handle(new RemoteActionRequest { Type = "focusWindow", Id = id });

        Assert.AreEqual(accepted, response.Success);
        Assert.AreEqual(accepted ? id : null, windows.Focused);
    }

    [TestMethod]
    [DataRow("minimizeWindow", WindowCommand.Minimize)]
    [DataRow("closeWindow", WindowCommand.Close)]
    [DataRow("killWindow", WindowCommand.Kill)]
    public void Handle_WindowCommands_ReachOnlyListedWindows(string type, WindowCommand command)
    {
        var windows = new RecordingWindowService();
        var handler = CreateHandler(windows: windows);

        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = type, Id = "0x20000" }).Success);
        Assert.IsNull(windows.Command);
        Assert.IsTrue(handler.Handle(new RemoteActionRequest { Type = type, Id = "131072" }).Success);
        Assert.AreEqual(command, windows.Command);
    }

    [TestMethod]
    [DataRow("https://www.youtube.com/watch?v=1", true)]
    [DataRow("HTTP://example.org", true)]
    [DataRow("file:///C:/Windows/System32/calc.exe", false)]
    [DataRow("javascript:alert(1)", false)]
    [DataRow("ms-settings:", false)]
    [DataRow("example.org", false)]
    public void Handle_LaunchUrl_OnlyOpensHttpAddresses(string url, bool accepted)
    {
        var launcher = new RecordingAppLauncher();
        var handler = CreateHandler(appLauncher: launcher);

        var response = handler.Handle(new RemoteActionRequest { Type = "launch", Url = url });

        Assert.AreEqual(accepted, response.Success);
        Assert.AreEqual(accepted, launcher.OpenedUrl is not null);
    }

    [TestMethod]
    public void Handle_OtherKey_DoesNotAskMixer()
    {
        var volumeService = new RecordingVolumeService(handlesMute: true);
        var handler = CreateHandler(volumeService: volumeService);

        handler.Handle(new RemoteActionRequest { Type = "key", Keys = ["MEDIA_PLAY_PAUSE"] });

        Assert.IsNull(volumeService.LastVolumeKey);
    }

    [TestMethod]
    [DataRow("Strip[3].Mute", null)]
    [DataRow("Strip[0].A1", 1d)]
    [DataRow("Strip[7].B3", 0d)]
    [DataRow("Bus[0].Mute", 1d)]
    [DataRow("Bus[4].Gain", -12.5d)]
    [DataRow("Strip[2].Gain", 12d)]
    public void Handle_VoicemeeterParameter_ForwardsAllowedValues(string parameter, double? value)
    {
        var voicemeeter = new RecordingVoicemeeterService();
        var handler = CreateHandler(voicemeeter: voicemeeter);

        var response = handler.Handle(new RemoteActionRequest
        {
            Type = "voicemeeterParameter",
            Parameter = parameter,
            Value = value
        });

        Assert.IsTrue(response.Success, response.Error);
        Assert.AreEqual(parameter, voicemeeter.LastParameter);
        Assert.AreEqual((float?)value, voicemeeter.LastValue);
    }

    [TestMethod]
    [DataRow("Command.Shutdown", 1d)]
    [DataRow("Strip[3].Label", null)]
    [DataRow("Bus[0].A1", 1d)]
    [DataRow("Strip[8].Mute", 1d)]
    [DataRow("Strip[3].Mute; Command.Shutdown", 1d)]
    [DataRow("Strip[3].Mute", 0.5d)]
    [DataRow("Strip[3].Gain", null)]
    [DataRow("Strip[3].Gain", 13d)]
    [DataRow(null, 1d)]
    public void Handle_VoicemeeterParameter_RejectsAnythingElse(string? parameter, double? value)
    {
        var voicemeeter = new RecordingVoicemeeterService();
        var handler = CreateHandler(voicemeeter: voicemeeter);

        var response = handler.Handle(new RemoteActionRequest
        {
            Type = "voicemeeterParameter",
            Parameter = parameter,
            Value = value
        });

        Assert.IsFalse(response.Success);
        Assert.IsNull(voicemeeter.LastParameter);
    }

    [TestMethod]
    public void Handle_VoicemeeterParameter_NotRunning_Fails()
    {
        var handler = CreateHandler(voicemeeter: new RecordingVoicemeeterService(running: false));

        var response = handler.Handle(new RemoteActionRequest { Type = "voicemeeterParameter", Parameter = "Strip[3].Mute" });

        Assert.IsFalse(response.Success);
        Assert.AreEqual("Voicemeeter is not running.", response.Error);
    }

    [TestMethod]
    [DataRow("obsScene", null, "Live", null, "SetCurrentProgramScene {\"sceneName\":\"Live\"}")]
    [DataRow("obsStream", null, null, null, "ToggleStream ")]
    [DataRow("obsStream", "start", null, null, "StartStream ")]
    [DataRow("obsStream", "stop", null, null, "StopStream ")]
    [DataRow("obsRecord", "toggle", null, null, "ToggleRecord ")]
    [DataRow("obsRecord", "pause", null, null, "PauseRecord ")]
    [DataRow("obsRecord", "resume", null, null, "ResumeRecord ")]
    [DataRow("obsRecord", "togglePause", null, null, "ToggleRecordPause ")]
    [DataRow("obsMute", null, "Mic/Aux", null, "ToggleInputMute {\"inputName\":\"Mic/Aux\"}")]
    [DataRow("obsMute", null, "Mic/Aux", true, "SetInputMute {\"inputName\":\"Mic/Aux\",\"inputMuted\":true}")]
    [DataRow("obsReplay", "start", null, null, "StartReplayBuffer ")]
    [DataRow("obsReplay", "save", null, null, "SaveReplayBuffer ")]
    [DataRow("obsVirtualCam", null, null, null, "ToggleVirtualCam ")]
    [DataRow("obsVirtualCam", "stop", null, null, "StopVirtualCam ")]
    public void Handle_Obs_SendsOnlyFixedRequests(string type, string? mode, string? name, bool? muted, string expected)
    {
        var obs = new RecordingObsService();
        var handler = CreateObsHandler(obs);

        var response = handler.Handle(new RemoteActionRequest { Type = type, Mode = mode, Name = name, Muted = muted });

        Assert.IsTrue(response.Success, response.Error);
        Assert.AreEqual(expected, obs.Requests.Single());
    }

    [TestMethod]
    [DataRow("obsScene", null, null)]
    [DataRow("obsScene", null, " ")]
    [DataRow("obsStream", "pause", null)]
    [DataRow("obsStream", "explode", null)]
    [DataRow("obsRecord", "delete", null)]
    [DataRow("obsMute", null, null)]
    [DataRow("obsReplay", "pause", null)]
    [DataRow("obsVirtualCam", "save", null)]
    public void Handle_Obs_RejectsAnythingElse(string type, string? mode, string? name)
    {
        var obs = new RecordingObsService();
        var handler = CreateObsHandler(obs);

        var response = handler.Handle(new RemoteActionRequest { Type = type, Mode = mode, Name = name });

        Assert.IsFalse(response.Success);
        Assert.IsEmpty(obs.Requests);
    }

    [TestMethod]
    public void Handle_ObsVolumeAndSource_ForwardValidValuesOnly()
    {
        var obs = new RecordingObsService();
        var handler = CreateObsHandler(obs);

        Assert.IsTrue(handler.Handle(new RemoteActionRequest { Type = "obsVolume", Name = "Mic/Aux", Value = -12.5 }).Success);
        Assert.IsTrue(handler.Handle(new RemoteActionRequest { Type = "obsSource", Name = "Live", Id = "7", Enabled = false }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "obsVolume", Name = "Mic/Aux", Value = 30 }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "obsVolume", Name = "Mic/Aux" }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "obsVolume", Value = -6 }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "obsSource", Name = "Live", Id = "-1", Enabled = true }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "obsSource", Name = "Live", Id = "7" }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "obsSource", Id = "7", Enabled = true }).Success);

        CollectionAssert.AreEqual(
            new[]
            {
                "SetInputVolume {\"inputName\":\"Mic/Aux\",\"inputVolumeDb\":-12.5}",
                "SetSceneItemEnabled {\"sceneName\":\"Live\",\"sceneItemId\":7,\"sceneItemEnabled\":false}"
            },
            obs.Requests);
    }

    [TestMethod]
    public void Handle_Ping_AnswersEvenWithoutAnyPermission()
    {
        using var session = new RemoteActionSession { Permissions = DevicePermissions.None };

        var response = CreateHandler().Handle(new RemoteActionRequest { Type = "ping", RequestId = "ping" }, session);

        Assert.IsTrue(response.Success);
        Assert.AreEqual("ping", response.RequestId);
    }

    [TestMethod]
    public void Handle_Obs_NotAllowedForMediaOnlyAndReportsObsErrors()
    {
        var obs = new RecordingObsService();
        var handler = CreateObsHandler(obs);

        var mediaOnly = handler.Handle(
            new RemoteActionRequest { Type = "obsStream", Mode = "start" },
            new RemoteActionSession { Permissions = DevicePermissions.Media });
        obs.Error = "OBS is not reachable.";
        var unreachable = handler.Handle(new RemoteActionRequest { Type = "obsRecord" });

        Assert.AreEqual(RemoteActionHandler.NotAllowedError, mediaOnly.Error);
        Assert.AreEqual("OBS is not reachable.", unreachable.Error);
        Assert.IsEmpty(obs.Requests);
        Assert.IsFalse(CreateHandler().Handle(new RemoteActionRequest { Type = "obsStream" }).Success);
    }

    [TestMethod]
    public async Task Handle_ObsWatch_PushesStatusUntilDisabled()
    {
        var status = new PollingBroadcaster<ObsMessage>(
            () => Task.FromResult(new ObsMessage("offline")),
            Timeout.InfiniteTimeSpan,
            announceCurrent: true,
            NullLogger.Instance);
        var pushed = new List<ObsMessage>();
        var session = new RemoteActionSession(onObs: pushed.Add);
        var handler = new RemoteActionHandler(
            new RecordingInputService(),
            new RecordingMouseService(),
            new RecordingPowerService(),
            NullLogger<RemoteActionHandler>.Instance,
            obs: new RecordingObsService(),
            obsStatus: status);

        Assert.IsTrue(handler.Handle(new RemoteActionRequest { Type = "obs", Enabled = true }, session).Success);
        await status.PollAsync();
        Assert.IsTrue(handler.Handle(new RemoteActionRequest { Type = "obs", Enabled = false }, session).Success);
        await status.PollAsync();

        Assert.AreEqual(new ObsMessage("offline"), pushed.Single());
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "obs" }, session).Success);
    }

    [TestMethod]
    public async Task Handle_ScreenCursorWatch_PushesShapeUntilDisabled()
    {
        var cursor = new PollingBroadcaster<ScreenCursorMessage>(
            () => Task.FromResult(new ScreenCursorMessage("text")),
            Timeout.InfiniteTimeSpan,
            announceCurrent: true,
            NullLogger.Instance);
        var pushed = new List<ScreenCursorMessage>();
        var session = new RemoteActionSession(onScreenCursor: pushed.Add);
        var handler = new RemoteActionHandler(
            new RecordingInputService(),
            new RecordingMouseService(),
            new RecordingPowerService(),
            NullLogger<RemoteActionHandler>.Instance,
            screenCursor: cursor);

        Assert.IsTrue(handler.Handle(new RemoteActionRequest { Type = "screenCursor", Enabled = true }, session).Success);
        await cursor.PollAsync();
        Assert.IsTrue(handler.Handle(new RemoteActionRequest { Type = "screenCursor", Enabled = false }, session).Success);
        await cursor.PollAsync();

        Assert.AreEqual(new ScreenCursorMessage("text"), pushed.Single());
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "screenCursor" }, session).Success);
        Assert.IsFalse(CreateHandler().Handle(new RemoteActionRequest { Type = "screenCursor", Enabled = true }, session).Success);
    }

    private static RemoteActionHandler CreateObsHandler(IObsService obs) =>
        new(
            new RecordingInputService(),
            new RecordingMouseService(),
            new RecordingPowerService(),
            NullLogger<RemoteActionHandler>.Instance,
            obs: obs);

    private sealed class RecordingObsService : IObsService
    {
        public List<string> Requests { get; } = [];

        public string? Error { get; set; }

        public bool IsInstalled => true;

        public Task<ObsMessage> ReadAsync() => Task.FromResult(new ObsMessage("offline"));

        public Task SendAsync(string requestType, System.Text.Json.Nodes.JsonObject? requestData = null)
        {
            if (Error is not null)
            {
                throw new NotSupportedException(Error);
            }

            Requests.Add($"{requestType} {requestData?.ToJsonString()}");
            return Task.CompletedTask;
        }
    }

    [TestMethod]
    public void Handle_ShutdownTimer_SchedulesAndCancels()
    {
        using var shutdownTimer = new ShutdownTimer(new RecordingPowerService(), NullLogger<ShutdownTimer>.Instance, TimeProvider.System);
        var handler = CreateHandler(shutdownTimer: shutdownTimer);
        var before = DateTimeOffset.Now;

        var scheduled = handler.Handle(new RemoteActionRequest { Type = "shutdownTimer", Minutes = 30 });

        Assert.IsTrue(scheduled.Success, scheduled.Error);
        Assert.IsNotNull(shutdownTimer.DueAt);
        Assert.IsTrue(shutdownTimer.DueAt >= before.AddMinutes(30));

        var cancelled = handler.Handle(new RemoteActionRequest { Type = "shutdownTimer", Minutes = 0 });

        Assert.IsTrue(cancelled.Success, cancelled.Error);
        Assert.IsNull(shutdownTimer.DueAt);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(-1)]
    [DataRow(1441)]
    public void Handle_ShutdownTimer_OutOfRange_Fails(int? minutes)
    {
        using var shutdownTimer = new ShutdownTimer(new RecordingPowerService(), NullLogger<ShutdownTimer>.Instance, TimeProvider.System);
        var handler = CreateHandler(shutdownTimer: shutdownTimer);

        var response = handler.Handle(new RemoteActionRequest { Type = "shutdownTimer", Minutes = minutes });

        Assert.IsFalse(response.Success);
        Assert.AreEqual("Action 'shutdownTimer' requires minutes between 0 and 1440.", response.Error);
        Assert.IsNull(shutdownTimer.DueAt);
    }

    [TestMethod]
    [DataRow("sleep", TimerAction.Sleep, "sleep")]
    [DataRow("displayOff", TimerAction.DisplayOff, "displayOff")]
    [DataRow(null, TimerAction.Shutdown, "shutdown")]
    public void Handle_ShutdownTimer_SchedulesChosenPowerAction(string? power, TimerAction expected, string pushed)
    {
        using var shutdownTimer = new ShutdownTimer(new RecordingPowerService(), NullLogger<ShutdownTimer>.Instance, TimeProvider.System);
        var handler = CreateHandler(shutdownTimer: shutdownTimer);

        var response = handler.Handle(new RemoteActionRequest { Type = "shutdownTimer", Minutes = 5, Power = power });

        Assert.IsTrue(response.Success, response.Error);
        Assert.AreEqual(expected, shutdownTimer.Action);
        Assert.AreEqual(pushed, shutdownTimer.Status.Action);
    }

    [TestMethod]
    public void Handle_ShutdownTimer_UnknownPower_Fails()
    {
        using var shutdownTimer = new ShutdownTimer(new RecordingPowerService(), NullLogger<ShutdownTimer>.Instance, TimeProvider.System);
        var handler = CreateHandler(shutdownTimer: shutdownTimer);

        var response = handler.Handle(new RemoteActionRequest { Type = "shutdownTimer", Minutes = 5, Power = "restart" });

        Assert.IsFalse(response.Success);
        Assert.IsNull(shutdownTimer.DueAt);
    }

    [TestMethod]
    public void Handle_DismissNotification_RemovesOnlyNumericIds()
    {
        var notifications = new RecordingPcNotifications();
        var handler = CreateHandler(pcNotifications: notifications);

        Assert.IsTrue(handler.Handle(new RemoteActionRequest { Type = "dismissNotification", Id = "4711" }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "dismissNotification", Id = "-1" }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "dismissNotification", Id = "99999999999" }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "dismissNotification" }).Success);

        CollectionAssert.AreEqual(new uint[] { 4711 }, notifications.Dismissed);
    }

    [TestMethod]
    public void Handle_DismissNotification_WithoutSupport_Fails()
    {
        var response = CreateHandler().Handle(new RemoteActionRequest { Type = "dismissNotification", Id = "1" });

        Assert.IsFalse(response.Success);
        Assert.AreEqual("Notifications are not supported.", response.Error);
    }

    [TestMethod]
    public void Handle_Brightness_SetsOnlyWholePercentOfKnownDisplays()
    {
        var brightness = new RecordingBrightnessService();
        var handler = CreateHandler(brightness: brightness);

        Assert.IsTrue(handler.Handle(new RemoteActionRequest { Type = "brightness", Id = "internal", Value = 40 }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "brightness", Id = "internal", Value = 101 }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "brightness", Id = "internal", Value = 12.5 }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "brightness", Id = "internal" }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "brightness", Id = "", Value = 40 }).Success);
        var unknown = handler.Handle(new RemoteActionRequest { Type = "brightness", Id = @"\\.\DISPLAY9", Value = 40 });

        Assert.IsFalse(unknown.Success);
        Assert.AreEqual("This display does not accept brightness changes.", unknown.Error);
        CollectionAssert.AreEqual(new[] { ("internal", 40) }, brightness.Set);
    }

    [TestMethod]
    public void Handle_Brightness_WithoutId_SetsEveryDisplay()
    {
        var brightness = new RecordingBrightnessService();

        var response = CreateHandler(brightness: brightness).Handle(new RemoteActionRequest { Type = "brightness", Value = 30 });

        Assert.IsTrue(response.Success, response.Error);
        CollectionAssert.AreEqual(new[] { ("internal", 30) }, brightness.Set);
    }

    [TestMethod]
    public void Handle_Brightness_WithoutSupport_Fails()
    {
        var response = CreateHandler().Handle(new RemoteActionRequest { Type = "brightness", Id = "internal", Value = 40 });

        Assert.IsFalse(response.Success);
        Assert.AreEqual("Brightness is not supported.", response.Error);
    }

    [TestMethod]
    public void Handle_PowerMode_SetsOnlyKnownModes()
    {
        var power = new RecordingPowerService();
        var handler = CreateHandler(powerService: power);

        Assert.IsTrue(handler.Handle(new RemoteActionRequest { Type = "powerMode", Mode = "Performance" }).Success);
        Assert.AreEqual("performance", power.PowerMode);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "powerMode", Mode = "turbo" }).Success);
        Assert.AreEqual("performance", power.PowerMode);
    }

    [TestMethod]
    public void Handle_DisplayMode_SetsOnlyKnownModes()
    {
        var power = new RecordingPowerService();
        var handler = CreateHandler(powerService: power);

        Assert.IsTrue(handler.Handle(new RemoteActionRequest { Type = "displayMode", Mode = "Extend" }).Success);
        Assert.AreEqual("extend", power.DisplayMode);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "displayMode", Mode = "mirror" }).Success);
        Assert.AreEqual("extend", power.DisplayMode);
        Assert.AreEqual(
            "Display mode is not supported on this system.",
            CreateHandler(powerService: new ThrowingPowerService())
                .Handle(new RemoteActionRequest { Type = "displayMode", Mode = "clone" }).Error);
    }

    [TestMethod]
    public void Handle_MonitorMode_ChecksTheActionAndPassesReasonsOn()
    {
        var displays = new RecordingDisplayService();
        var handler = CreateHandler(displays: displays);

        Assert.IsTrue(handler.Handle(new RemoteActionRequest { Type = "monitorMode", Id = "0-1-2", Mode = "Extend" }).Success);
        Assert.IsTrue(handler.Handle(new RemoteActionRequest { Type = "monitorMode", Id = "0-1-2", Mode = "clone", Monitor = "0-1-1" }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "monitorMode", Id = "0-1-2", Mode = "clone" }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "monitorMode", Id = "0-1-2", Mode = "off", Monitor = "0-1-1" }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "monitorMode", Id = "0-1-2", Mode = "mirror" }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "monitorMode", Mode = "off" }).Success);
        CollectionAssert.AreEqual(new[] { ("0-1-2", "extend", null), ("0-1-2", "clone", "0-1-1") }, displays.Calls);

        displays.Refusal = "At least one monitor has to stay on.";
        Assert.AreEqual(
            displays.Refusal,
            handler.Handle(new RemoteActionRequest { Type = "monitorMode", Id = "0-1-2", Mode = "off" }).Error);
        Assert.AreEqual(
            "Setting up single monitors is not supported.",
            CreateHandler().Handle(new RemoteActionRequest { Type = "monitorMode", Id = "0-1-2", Mode = "off" }).Error);
    }

    [TestMethod]
    public void Handle_KillProcess_NeedsNumericIdAndMatchingName()
    {
        var processes = new RecordingProcessService();
        var handler = CreateHandler(processes: processes);

        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "killProcess", Id = "42" }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "killProcess", Id = "4x", Name = "notepad" }).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "killProcess", Id = "42", Name = "other" }).Success);
        Assert.IsNull(processes.Killed);
        Assert.IsTrue(handler.Handle(new RemoteActionRequest { Type = "killProcess", Id = "42", Name = "notepad" }).Success);
        Assert.AreEqual(42, processes.Killed);
        Assert.IsFalse(handler.Handle(
            new RemoteActionRequest { Type = "killProcess", Id = "42", Name = "notepad" },
            new RemoteActionSession { Permissions = DevicePermissions.Media }).Success);
        Assert.IsFalse(CreateHandler().Handle(
            new RemoteActionRequest { Type = "killProcess", Id = "42", Name = "notepad" }).Success);
    }

    [TestMethod]
    public void Handle_MicMute_SetsOrTogglesAnExistingMicrophone()
    {
        var volume = new RecordingVolumeService();
        var handler = CreateHandler(volumeService: volume);

        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "micMute" }).Success);
        Assert.IsNull(volume.MicMuted);
        Assert.IsTrue(handler.Handle(new RemoteActionRequest { Type = "micMute", Muted = true }).Success);
        Assert.AreEqual(true, volume.MicMuted);
        Assert.IsTrue(handler.Handle(new RemoteActionRequest { Type = "micMute" }).Success);
        Assert.AreEqual(false, volume.MicMuted);
        Assert.IsFalse(CreateHandler().Handle(new RemoteActionRequest { Type = "micMute", Muted = true }).Success);
        Assert.IsFalse(handler.Handle(
            new RemoteActionRequest { Type = "micMute", Muted = false },
            new RemoteActionSession { Permissions = DevicePermissions.Media }).Success);
    }

    [TestMethod]
    public void Handle_PowerMode_UnsupportedSystem_Fails()
    {
        var response = CreateHandler(powerService: new ThrowingPowerService())
            .Handle(new RemoteActionRequest { Type = "powerMode", Mode = "balanced" });

        Assert.IsFalse(response.Success);
        Assert.AreEqual("Power mode is not supported on this system.", response.Error);
    }

    [TestMethod]
    public void Handle_FailingPowerAction_ReturnsFailure()
    {
        var handler = CreateHandler(powerService: new ThrowingPowerService());

        var response = handler.Handle(new RemoteActionRequest { Type = "shutdown" });

        Assert.IsFalse(response.Success);
        Assert.AreEqual("Action failed.", response.Error);
    }

    private sealed class ThrowingPowerService : IPowerService
    {
        public void Shutdown() => throw new InvalidOperationException("nope");

        public void Restart() => throw new InvalidOperationException("nope");

        public void Sleep() => throw new InvalidOperationException("nope");

        public void Lock() => throw new InvalidOperationException("nope");

        public void TurnOffDisplay() => throw new NotSupportedException("not here");
    }

    private sealed class BlockedInputService : IInputService
    {
        public void PressKey(string key) => throw new InputBlockedException();

        public void PressHotkey(IReadOnlyList<string> keys) => throw new InputBlockedException();

        public void TypeText(string text) => throw new InputBlockedException();

        public void KeyDown(string key) => throw new InputBlockedException();

        public void KeyUp(string key) => throw new InputBlockedException();
    }

    private sealed class RecordingVolumeService(bool handlesMute = false) : IVolumeService
    {
        public int? LastVolume { get; private set; }

        public string? LastVolumeKey { get; private set; }

        public void SetVolume(int percent)
        {
            LastVolume = percent;
        }

        public bool TryHandleVolumeKey(string key)
        {
            LastVolumeKey = key;
            return handlesMute;
        }

        public bool? MicMuted { get; private set; }

        public void SetMicMuted(bool muted)
        {
            MicMuted = muted;
        }
    }

    private sealed class RecordingVoicemeeterService(bool running = true) : IVoicemeeterService
    {
        public string? LastParameter { get; private set; }

        public float? LastValue { get; private set; }

        public bool IsInstalled => true;

        public Task<VoicemeeterMessage> ReadAsync() => Task.FromResult(new VoicemeeterMessage(null, null));

        public void SetParameter(string parameter, float? value)
        {
            if (!running)
            {
                throw new NotSupportedException("Voicemeeter is not running.");
            }

            LastParameter = parameter;
            LastValue = value;
        }
    }

    private sealed class RecordingMediaControl : IMediaControl
    {
        public double? LastSeek { get; private set; }

        public MediaCover? Cover => null;

        public void Seek(double seconds)
        {
            LastSeek = seconds;
        }
    }

    private sealed class RecordingAppVolumeService(params AppVolume[] apps) : IAppVolumeService
    {
        public List<(string Id, int? Volume, bool? Muted)> Changes { get; } = [];

        public (string Id, int? Volume, bool? Muted)? LastChange => Changes.Count > 0 ? Changes[^1] : null;

        public string? Output { get; private set; }

        public Task<AppVolumesMessage> ReadAppsAsync() =>
            Task.FromResult(new AppVolumesMessage(apps, [new AudioOutput("{0.0.0.00000000}.{speakers}", "Lautsprecher", true)]));

        public void SetApp(string id, int? volume, bool? muted)
        {
            Changes.Add((id, volume, muted));
        }

        public void SetOutput(string id)
        {
            Output = id;
        }
    }

    private sealed class RecordingWindowService : IWindowService
    {
        public string? Focused { get; private set; }

        public WindowCommand? Command { get; private set; }

        public IReadOnlyList<OpenWindow> ListWindows() => [new OpenWindow("131072", "Editor", "Notepad")];

        public bool TryApply(string id, WindowCommand command)
        {
            Focused = ListWindows().Any(window => window.Id == id) ? id : null;
            Command = Focused is null ? null : command;
            return Focused is not null;
        }
    }

    private sealed class RecordingAppLauncher(params string[] apps) : IAppLauncher
    {
        public string? Launched { get; private set; }

        public Uri? OpenedUrl { get; private set; }

        public IReadOnlyList<string> ListApps() => apps;

        public bool TryLaunchApp(string name)
        {
            Launched = apps.FirstOrDefault(app => string.Equals(app, name, StringComparison.OrdinalIgnoreCase));
            return Launched is not null;
        }

        public void OpenUrl(Uri url)
        {
            OpenedUrl = url;
        }
    }

    private static RemoteActionHandler CreateHandler(
        IInputService? inputService = null,
        RecordingMouseService? mouseService = null,
        IPowerService? powerService = null,
        IVolumeService? volumeService = null,
        ShutdownTimer? shutdownTimer = null,
        IVoicemeeterService? voicemeeter = null,
        IMediaControl? mediaControl = null,
        IAppVolumeService? appVolumes = null,
        IAppLauncher? appLauncher = null,
        IWindowService? windows = null,
        IPcNotifications? pcNotifications = null,
        IBrightnessService? brightness = null,
        IProcessService? processes = null,
        IDisplayService? displays = null)
    {
        return new RemoteActionHandler(
            inputService ?? new RecordingInputService(),
            mouseService ?? new RecordingMouseService(),
            powerService ?? new RecordingPowerService(),
            NullLogger<RemoteActionHandler>.Instance,
            volumeService: volumeService,
            shutdownTimer: shutdownTimer,
            voicemeeter: voicemeeter,
            mediaControl: mediaControl,
            appVolumes: appVolumes,
            appLauncher: appLauncher,
            windows: windows,
            pcNotifications: pcNotifications,
            brightness: brightness,
            processes: processes,
            displays: displays);
    }

    private sealed class RecordingProcessService : IProcessService
    {
        public int? Killed { get; private set; }

        public Task<IReadOnlyList<ProcessInfo>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProcessInfo>>([new ProcessInfo(42, "notepad", 3, 20)]);

        public bool TryKill(int id, string name)
        {
            if (id != 42 || name != "notepad")
            {
                return false;
            }

            Killed = id;
            return true;
        }
    }

    private sealed class RecordingBrightnessService : IBrightnessService
    {
        public List<(string Id, int Percent)> Set { get; } = [];

        public IReadOnlyList<MonitorBrightness> List() => [new("internal", 100)];

        public bool TrySet(string id, int percent)
        {
            if (id != "internal")
            {
                return false;
            }

            Set.Add((id, percent));
            return true;
        }
    }

    private sealed class RecordingPcNotifications : IPcNotifications
    {
        public List<uint> Dismissed { get; } = [];

        public void Dismiss(uint id) => Dismissed.Add(id);
    }

    private sealed class RecordingPowerService : IPowerService
    {
        public string? LastAction { get; private set; }

        public void Shutdown()
        {
            LastAction = "shutdown";
        }

        public void Restart()
        {
            LastAction = "restart";
        }

        public void Sleep()
        {
            LastAction = "sleep";
        }

        public void Lock()
        {
            LastAction = "lock";
        }

        public void TurnOffDisplay()
        {
            LastAction = "displayOff";
        }

        public string? PowerMode { get; private set; }

        public void SetPowerMode(string mode)
        {
            PowerMode = mode;
        }

        public string? DisplayMode { get; private set; }

        public void SetDisplayMode(string mode)
        {
            DisplayMode = mode;
        }
    }

    private sealed class RecordingDisplayService : IDisplayService
    {
        public List<(string Id, string Mode, string? CloneOf)> Calls { get; } = [];

        public string? Refusal { get; set; }

        public IReadOnlyList<DisplayMonitor> List() => [];

        public void Set(string id, string mode, string? cloneOf)
        {
            if (Refusal is not null)
            {
                throw new InvalidOperationException(Refusal);
            }

            Calls.Add((id, mode, cloneOf));
        }
    }

    private sealed class RecordingInputService : IInputService
    {
        public string? PressedKey { get; private set; }

        public IReadOnlyList<string>? LastHotkey { get; private set; }

        public void PressKey(string key)
        {
            PressedKey = key;
        }

        public void PressHotkey(IReadOnlyList<string> keys)
        {
            LastHotkey = keys;
        }

        public void TypeText(string text)
        {
        }

        public void KeyDown(string key)
        {
        }

        public void KeyUp(string key)
        {
        }
    }

    private sealed class RecordingMouseService : IMouseService
    {
        public List<string> Calls { get; } = [];

        public void MoveRelative(int deltaX, int deltaY)
        {
        }

        public void MoveToScreen(double x, double y, string? monitor)
        {
            Calls.Add(FormattableString.Invariant($"moveTo {x},{y}{(monitor is null ? "" : " " + monitor)}"));
        }

        public void ClickLeft()
        {
            Calls.Add("click left");
        }

        public void ClickRight()
        {
            Calls.Add("click right");
        }

        public void ClickMiddle()
        {
        }

        public string? LastButtonDown { get; private set; }

        public string? LastButtonUp { get; set; }

        public int? LastScrollDelta { get; private set; }

        public int? LastHorizontalScrollDelta { get; private set; }

        public void ButtonDown(string button)
        {
            LastButtonDown = button;
        }

        public void ButtonUp(string button)
        {
            LastButtonUp = button;
        }

        public void Scroll(int delta)
        {
            LastScrollDelta = delta;
        }

        public void ScrollHorizontal(int delta)
        {
            LastHorizontalScrollDelta = delta;
        }
    }

    [TestMethod]
    public void Handle_MarksOnlyPermissionsTheSessionUsedSuccessfully()
    {
        var handler = new RemoteActionHandler(
            new RecordingInputService(),
            new RecordingMouseService(),
            new RecordingPowerService(),
            NullLogger<RemoteActionHandler>.Instance);
        var session = new RemoteActionSession { Permissions = DevicePermissions.Input | DevicePermissions.Media };

        Assert.IsTrue(handler.Handle(new RemoteActionRequest { Type = "mouseMove", DeltaX = 1, DeltaY = 1 }, session).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "lock" }, session).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "volume", Volume = 500 }, session).Success);

        Assert.AreEqual(DevicePermissions.Input, session.UsedPermissions);
    }
}
