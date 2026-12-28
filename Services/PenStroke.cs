using YFRemote.Server.Models;

namespace YFRemote.Server.Services;

internal enum PenFrameKind
{
    Hover,
    Down,
    Move,
    Up,
    Leave
}

// Eine Meldung an Windows, X/Y in ganzen Pixeln.
internal readonly record struct PenFrame(PenFrameKind Kind, int X, int Y, PenState State);

// Macht aus den genauen Stiftpositionen die Meldungen fuer das synthetische Stiftgeraet. Das nimmt nur
// ganze Pixel. Das Tablet schickt bis zu 240 Punkte pro Sekunde; bei einem langsamen Strich liegen sie
// unter einem Pixel auseinander, und jeder gerundet weitergegeben ergibt schraeg eine Treppe aus Schritten
// von 0, 45 und 90 Grad. Darum zaehlt mit aufgesetzter Spitze ein Punkt erst nach MinStep Pixeln, und
// zwischen MinStep und MaxStep nur, wenn er fast genau auf einem Pixel liegt.
internal sealed class PenStroke
{
    private const double MinStep = 2;
    private const double MaxStep = 5;
    private const double MaxRounding = 0.25;
    private const double PressureStep = 0.03;

    private PenFrame? last;
    // Der neueste Punkt, solange er noch nicht gemeldet ist.
    private (double X, double Y, PenState State)? held;

    public bool InContact => last?.State.Contact == true;

    public IReadOnlyList<PenFrame> Next(double x, double y, PenState state)
    {
        if (last is not { State.Contact: true } previous)
        {
            return [Send(state.Contact ? PenFrameKind.Down : PenFrameKind.Hover, x, y, state)];
        }

        if (!state.Contact)
        {
            // UP muss dort liegen, wo das letzte UPDATE lag, sonst lehnt Windows es ab und verwirft den
            // Kontakt. Der Strich geht darum erst noch bis zum Ende.
            var frames = new List<PenFrame>();
            var end = (held?.State ?? previous.State) with { Barrel = previous.State.Barrel, Eraser = previous.State.Eraser };
            if (Round(x) != previous.X || Round(y) != previous.Y)
            {
                frames.Add(Send(PenFrameKind.Move, x, y, end));
            }

            frames.Add(Send(PenFrameKind.Up, x, y, state));
            return frames;
        }

        if (state.Barrel != previous.State.Barrel || state.Eraser != previous.State.Eraser || IsWorthSending(x, y, previous))
        {
            return [Send(PenFrameKind.Move, x, y, state)];
        }

        if (Math.Abs(state.Pressure - previous.State.Pressure) >= PressureStep)
        {
            // Nur fester oder leichter gedrueckt: der Druck zaehlt sofort, die Stelle bleibt.
            var frame = Send(PenFrameKind.Move, previous.X, previous.Y, state);
            held = (x, y, state);
            return [frame];
        }

        held = (x, y, state);
        return [];
    }

    // Ein still aufgesetzter Stift: Windows braucht weiter Meldungen, und der Strich holt den letzten Rest auf.
    public PenFrame? Hold()
    {
        if (last is not { State.Contact: true } previous)
        {
            return null;
        }

        return held is { } rest
            ? Send(PenFrameKind.Move, rest.X, rest.Y, rest.State)
            : previous with { Kind = PenFrameKind.Move };
    }

    // Erst die Spitze abheben, dann den Stift aus der Reichweite nehmen.
    public IReadOnlyList<PenFrame> Leave()
    {
        if (last is not { } previous)
        {
            return [];
        }

        var frames = new List<PenFrame>();
        var gone = previous.State with { Contact = false, Pressure = 0 };
        if (previous.State.Contact)
        {
            frames.AddRange(held is { } rest ? Next(rest.X, rest.Y, gone) : Next(previous.X, previous.Y, gone));
        }

        frames.Add(new PenFrame(PenFrameKind.Leave, last.Value.X, last.Value.Y, gone));
        Reset();
        return frames;
    }

    // Windows hat den Stift verworfen: der naechste Punkt beginnt neu.
    public void Reset()
    {
        last = null;
        held = null;
    }

    private static bool IsWorthSending(double x, double y, PenFrame previous)
    {
        var distance = Math.Sqrt(Math.Pow(x - previous.X, 2) + Math.Pow(y - previous.Y, 2));
        return distance >= MaxStep
            || (distance >= MinStep && Math.Abs(x - Round(x)) <= MaxRounding && Math.Abs(y - Round(y)) <= MaxRounding);
    }

    private PenFrame Send(PenFrameKind kind, double x, double y, PenState state)
    {
        var frame = new PenFrame(kind, Round(x), Round(y), state);
        last = frame;
        held = null;
        return frame;
    }

    private static int Round(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);
}
