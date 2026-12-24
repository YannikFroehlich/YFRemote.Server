using YFRemote.Server.Models;
using YFRemote.Server.WebSockets;

namespace YFRemote.Server.Services;

public sealed partial class RemoteActionHandler
{
    private RemoteActionResponse HandleKey(IReadOnlyList<string> keys)
    {
        if (keys.Count != 1)
        {
            return Fail("Action 'key' requires exactly one key.");
        }

        logger.LogDebug("Executing key action: {Key}", keys[0]);
        if (keys[0] is "VOLUME_MUTE" or "VOLUME_UP" or "VOLUME_DOWN"
            && volumeService?.TryHandleVolumeKey(keys[0]) == true)
        {
            logger.LogDebug("Volume key handled by the audio mixer instead of the OS.");
            return RemoteActionResponse.Ok();
        }

        inputService.PressKey(keys[0]);
        logger.LogDebug("Key action succeeded: {Key}", keys[0]);

        return RemoteActionResponse.Ok();
    }

    private RemoteActionResponse HandleHotkey(IReadOnlyList<string> keys)
    {
        if (keys.Count < 2)
        {
            return Fail("Action 'hotkey' requires at least two keys.");
        }

        if (keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != keys.Count)
        {
            return Fail("Hotkey keys must be distinct.");
        }

        logger.LogDebug("Executing hotkey action: {Keys}", string.Join("+", keys));
        var free = heldKeys.WithoutHeldModifiers(keys);
        if (free.Count == 1)
        {
            inputService.PressKey(free[0]);
        }
        else if (free.Count > 1)
        {
            inputService.PressHotkey(free);
        }
        logger.LogDebug("Hotkey action succeeded: {Keys}", string.Join("+", keys));

        return RemoteActionResponse.Ok();
    }

    private const int MaxHeldKeys = 4;

    // Eigener Button mit "Gedrueckt halten". Nur mit Verbindung: mit ihr geht die Taste spaetestens hoch.
    private RemoteActionResponse HandleHeldKeys(IReadOnlyList<string> keys, bool isDown, RemoteActionSession? session)
    {
        var actionName = isDown ? "keyDown" : "keyUp";
        if (session is null)
        {
            return Fail($"Action '{actionName}' requires a connection.");
        }

        if (keys.Count is < 1 or > MaxHeldKeys || keys.Distinct().Count() != keys.Count)
        {
            return Fail($"Action '{actionName}' requires 1 to {MaxHeldKeys} distinct keys.");
        }

        if (isDown)
        {
            heldKeys.Press(session, keys);
            session.HoldMouseButton(KeysHoldKey, () => heldKeys.ReleaseAll(session));
        }
        else
        {
            heldKeys.Release(session, keys);
        }

        return RemoteActionResponse.Ok();
    }

    // Kreativ- und Zeichenprogramme nutzen Strg+Umschalt+Z fuer Wiederholen statt Strg+Y
    // (z. B. Krita, Photoshop, GIMP, Blender, Affinity, Inkscape, Figma, Clip Studio).
    private static readonly string[] CtrlShiftZRedoApps =
    [
        "krita",
        "photoshop",
        "illustrator",
        "indesign",
        "after effects",
        "afterfx",
        "premiere",
        "gimp",
        "inkscape",
        "blender",
        "affinity",
        "figma",
        "clip studio",
        "clipstudio",
        "medibang",
        "firealpaca",
        "rebelle",
        "aseprite",
        "corel painter",
        "davinci",
        "pureref",
        "zbrush",
        "substance",
        "excalidraw",
    ];

    internal static string[] RedoShortcutForApp(string? appName)
    {
        if (!string.IsNullOrWhiteSpace(appName))
        {
            foreach (var token in CtrlShiftZRedoApps)
            {
                if (appName.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    return ["CTRL", "SHIFT", "Z"];
                }
            }
        }

        return ["CTRL", "Y"];
    }

    private RemoteActionResponse HandleRedo()
    {
        var keys = RedoShortcutForApp(windows?.GetForegroundApp());
        logger.LogDebug("Executing app-aware redo: {Keys}", string.Join("+", keys));
        inputService.PressHotkey(keys);
        return RemoteActionResponse.Ok();
    }

    private RemoteActionResponse HandleText(RemoteActionRequest request)
    {
        var text = request.Text;

        if (string.IsNullOrEmpty(text))
        {
            return Fail("Action 'text' requires text.");
        }

        if (text.Length > MaxTextLength)
        {
            return Fail($"text must be at most {MaxTextLength} characters.");
        }

        // Nur die Länge loggen, nicht den Inhalt: der Text kann beliebige, ggf. sensible
        // Nutzereingaben enthalten.
        logger.LogDebug("Executing text action with {Length} characters.", text.Length);
        inputService.TypeText(text);
        logger.LogDebug("Text action succeeded.");

        return RemoteActionResponse.Ok();
    }

    private RemoteActionResponse HandleMouseMove(RemoteActionRequest request)
    {
        if (request.DeltaX is null || request.DeltaY is null)
        {
            return Fail("Action 'mouseMove' requires deltaX and deltaY.");
        }

        if (!IsInRange(request.DeltaX.Value, MinMouseMoveDelta, MaxMouseMoveDelta))
        {
            return Fail($"deltaX must be between {MinMouseMoveDelta} and {MaxMouseMoveDelta}.");
        }

        if (!IsInRange(request.DeltaY.Value, MinMouseMoveDelta, MaxMouseMoveDelta))
        {
            return Fail($"deltaY must be between {MinMouseMoveDelta} and {MaxMouseMoveDelta}.");
        }

        logger.LogTrace(
            "Executing mouseMove action: deltaX={DeltaX}, deltaY={DeltaY}",
            request.DeltaX.Value,
            request.DeltaY.Value);

        mouseService.MoveRelative(request.DeltaX.Value, request.DeltaY.Value);

        return RemoteActionResponse.Ok();
    }

    // Ein Tipp ins Bild des Tabs "Bildschirm": Zeiger an die Stelle, dann klicken.
    private RemoteActionResponse HandleScreenClick(RemoteActionRequest request)
    {
        if (request.X is not { } x || request.Y is not { } y || !(x is >= 0 and <= 1) || !(y is >= 0 and <= 1))
        {
            return Fail("Action 'screenClick' requires x and y between 0 and 1.");
        }

        if (request.Button?.Trim().ToLowerInvariant() is not ("left" or "right"))
        {
            return Fail("Action 'screenClick' requires button 'left' or 'right'.");
        }

        mouseService.MoveToScreen(x, y, request.Monitor);
        return HandleMouseClick(request);
    }

    // Ziehen im Bild des Tabs "Bildschirm": der Zeiger folgt dem Finger, gedrueckt wird mit mouseDown.
    private RemoteActionResponse HandleScreenMove(RemoteActionRequest request)
    {
        if (request.X is not { } x || request.Y is not { } y || !(x is >= 0 and <= 1) || !(y is >= 0 and <= 1))
        {
            return Fail("Action 'screenMove' requires x and y between 0 and 1.");
        }

        mouseService.MoveToScreen(x, y, request.Monitor);
        return RemoteActionResponse.Ok();
    }

    // Finger im Bild des Tabs "Bildschirm" als echte Touch-Eingabe. Wie mouseDown merkt sich die
    // Verbindung liegende Finger, damit sie bei einem Abbruch nicht am PC liegen bleiben.
    private RemoteActionResponse HandleTouch(RemoteActionRequest request, RemoteActionSession? session)
    {
        if (touch is null)
        {
            return Fail("Touch input is not supported on this server.");
        }

        var points = request.Points ?? [];
        if (points.Count > MaxTouchPoints
            || points.Any(point => point is null || point.Id is < 0 or >= MaxTouchPoints || !(point.X is >= 0 and <= 1) || !(point.Y is >= 0 and <= 1))
            || points.Select(point => point.Id).Distinct().Count() != points.Count)
        {
            return Fail($"Action 'touch' requires up to {MaxTouchPoints} points with distinct ids 0-{MaxTouchPoints - 1} and x and y between 0 and 1.");
        }

        var monitor = request.Monitor;
        touch.Apply(points, monitor);
        if (points.Count == 0)
        {
            session?.ReleaseMouseButton(TouchHoldKey);
        }
        else
        {
            session?.HoldMouseButton(TouchHoldKey, () => touch.Apply([], monitor));
        }

        return RemoteActionResponse.Ok();
    }

    private const int MaxTouchPoints = 10;
    private const int MaxPenBatch = 32;
    private const string TouchHoldKey = "touch";
    private const string PenHoldKey = "pen";
    private const string KeysHoldKey = "keys";

    // Der Stift mit "Touch" und im Zeichentablett: wie bei den Fingern nimmt ein Abbruch der Verbindung ihn vom Bildschirm.
    private RemoteActionResponse HandlePen(RemoteActionRequest request, RemoteActionSession? session)
    {
        if (touch is null)
        {
            return Fail("Touch input is not supported on this server.");
        }

        var monitor = request.Monitor;
        if (request.PenPoints is { } batch)
        {
            if (batch.Count == 0 || batch.Count > MaxPenBatch || batch.Any(point => point is null || !IsValidPenState(point)))
            {
                return Fail($"Action 'pen' requires 1 to {MaxPenBatch} penPoints with x, y and pressure between 0 and 1 and tiltX and tiltY between -90 and 90.");
            }

            touch.ApplyPenBatch(batch, monitor);
            session?.HoldMouseButton(PenHoldKey, () => touch.ApplyPen(null, monitor));
            return RemoteActionResponse.Ok();
        }

        var pen = request.Pen;
        if (pen is not null && !IsValidPenState(pen))
        {
            return Fail("Action 'pen' requires x, y and pressure between 0 and 1 and tiltX and tiltY between -90 and 90.");
        }

        touch.ApplyPen(pen, monitor);
        if (pen is null)
        {
            session?.ReleaseMouseButton(PenHoldKey);
        }
        else
        {
            session?.HoldMouseButton(PenHoldKey, () => touch.ApplyPen(null, monitor));
        }

        return RemoteActionResponse.Ok();
    }

    private static bool IsValidPenState(PenState pen) =>
        pen.X is >= 0 and <= 1
        && pen.Y is >= 0 and <= 1
        && pen.Pressure is >= 0 and <= 1
        && pen.TiltX is >= -90 and <= 90
        && pen.TiltY is >= -90 and <= 90;

    private RemoteActionResponse HandleMouseClick(RemoteActionRequest request)
    {
        var button = request.Button?.Trim().ToLowerInvariant();

        if (string.IsNullOrWhiteSpace(button))
        {
            return Fail("Action 'mouseClick' requires button.");
        }

        switch (button)
        {
            case "left":
                logger.LogDebug("Executing mouseClick action: left");
                mouseService.ClickLeft();
                logger.LogDebug("Mouse left click succeeded.");
                return RemoteActionResponse.Ok();

            case "right":
                logger.LogDebug("Executing mouseClick action: right");
                mouseService.ClickRight();
                logger.LogDebug("Mouse right click succeeded.");
                return RemoteActionResponse.Ok();

            case "middle":
                logger.LogDebug("Executing mouseClick action: middle");
                mouseService.ClickMiddle();
                logger.LogDebug("Mouse middle click succeeded.");
                return RemoteActionResponse.Ok();

            default:
                return Fail($"Unsupported mouse button: {request.Button}");
        }
    }

    private RemoteActionResponse HandleMouseButton(RemoteActionRequest request, bool isDown, RemoteActionSession? session)
    {
        var actionName = isDown ? "mouseDown" : "mouseUp";
        var button = request.Button?.Trim().ToLowerInvariant();

        if (string.IsNullOrWhiteSpace(button))
        {
            return Fail($"Action '{actionName}' requires button.");
        }

        if (button is not ("left" or "right" or "middle"))
        {
            return Fail($"Unsupported mouse button: {request.Button}");
        }

        logger.LogDebug("Executing {Action} action: {Button}", actionName, button);

        if (isDown)
        {
            mouseService.ButtonDown(button);
            session?.HoldMouseButton(button, () => mouseService.ButtonUp(button));
        }
        else
        {
            mouseService.ButtonUp(button);
            session?.ReleaseMouseButton(button);
        }

        logger.LogDebug("Mouse {Button} {Action} succeeded.", button, actionName);

        return RemoteActionResponse.Ok();
    }

    private RemoteActionResponse HandleMouseScroll(RemoteActionRequest request)
    {
        if (request.Delta is null && request.DeltaX is null)
        {
            return Fail("Action 'mouseScroll' requires delta or deltaX.");
        }

        if (request.Delta is not null && !IsInRange(request.Delta.Value, MinMouseScrollDelta, MaxMouseScrollDelta))
        {
            return Fail($"delta must be between {MinMouseScrollDelta} and {MaxMouseScrollDelta}.");
        }

        if (request.DeltaX is not null && !IsInRange(request.DeltaX.Value, MinMouseScrollDelta, MaxMouseScrollDelta))
        {
            return Fail($"deltaX must be between {MinMouseScrollDelta} and {MaxMouseScrollDelta}.");
        }

        if (request.Delta is not null)
        {
            logger.LogTrace("Executing mouseScroll action: delta={Delta}", request.Delta.Value);
            mouseService.Scroll(request.Delta.Value);
        }

        if (request.DeltaX is not null)
        {
            logger.LogTrace("Executing mouseScroll action: deltaX={DeltaX}", request.DeltaX.Value);
            mouseService.ScrollHorizontal(request.DeltaX.Value);
        }

        return RemoteActionResponse.Ok();
    }

    // Strg + Mausrad: so liefert auch ein echtes Touchpad das Spreizen, Chrome, Office und der
    // Explorer zoomen damit.
    private RemoteActionResponse HandleMouseZoom(RemoteActionRequest request)
    {
        if (request.Delta is null || !IsInRange(request.Delta.Value, MinMouseScrollDelta, MaxMouseScrollDelta))
        {
            return Fail($"Action 'mouseZoom' requires delta between {MinMouseScrollDelta} and {MaxMouseScrollDelta}.");
        }

        inputService.KeyDown("CTRL");
        try
        {
            mouseService.Scroll(request.Delta.Value);
        }
        finally
        {
            inputService.KeyUp("CTRL");
        }

        return RemoteActionResponse.Ok();
    }

    private RemoteActionResponse HandleGamepad(RemoteActionRequest request, RemoteActionSession? session)
    {
        if (gamepadService is null || session is null)
        {
            return Fail("Gamepad is not supported.");
        }

        if (request.Gamepad is null)
        {
            return Fail("Action 'gamepad' requires gamepad.");
        }

        // Erst mit dem ersten Controller-Zustand anstecken, nicht schon beim Verbinden: sonst
        // saehen Spiele fuer jedes Geraet im Maus- oder Tastaturmodus einen Controller.
        session.Gamepad ??= gamepadService.Connect(session.Rumble);
        session.Gamepad.Update(request.Gamepad);

        return RemoteActionResponse.Ok();
    }

    private static RemoteActionResponse HandleGamepadDisconnect(RemoteActionSession? session)
    {
        session?.DisconnectGamepad();
        return RemoteActionResponse.Ok();
    }
}
