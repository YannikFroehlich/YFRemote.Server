using YFRemote.Server.Models;
using YFRemote.Server.Services;

namespace YFRemote.Server.Tests.Services;

[TestClass]
public sealed class PenStrokeTests
{
    private static PenState Touching(double pressure = 0.5) => new(0, 0, pressure, Contact: true);

    private static PenState Hovering => new(0, 0);

    // Langsam gezogen kommen die Punkte dichter als ein Pixel. Zwischen zwei Meldungen muss die Richtung
    // trotzdem stimmen, sonst sieht der Strich wie eine Treppe aus.
    [TestMethod]
    [DataRow(10)]
    [DataRow(20)]
    [DataRow(33)]
    [DataRow(45)]
    [DataRow(70)]
    public void Next_SlowSlantedStrokeHasNoStairs(double degrees)
    {
        var stroke = new PenStroke();
        var (cos, sin) = (Math.Cos(degrees * Math.PI / 180), Math.Sin(degrees * Math.PI / 180));
        var frames = new List<PenFrame>(stroke.Next(100, 100, Touching()));
        for (var length = 0.4; length < 300; length += 0.4)
        {
            frames.AddRange(stroke.Next(100 + length * cos, 100 + length * sin, Touching()));
        }

        Assert.IsTrue(frames.Count > 50, $"only {frames.Count} points");
        for (var index = 1; index < frames.Count; index++)
        {
            var (dx, dy) = (frames[index].X - frames[index - 1].X, frames[index].Y - frames[index - 1].Y);
            var angle = Math.Atan2(dy, dx) * 180 / Math.PI;
            Assert.IsTrue(Math.Abs(angle - degrees) < 20, $"step {index} goes {angle:0} degrees");
        }
    }

    [TestMethod]
    public void Next_FastStrokeKeepsEveryPoint()
    {
        var stroke = new PenStroke();
        stroke.Next(0, 0, Touching());

        for (var x = 6.4; x < 600; x += 6.4)
        {
            Assert.AreEqual(PenFrameKind.Move, stroke.Next(x, 0.3, Touching()).Single().Kind);
        }
    }

    [TestMethod]
    public void Next_LiftsWhereTheStrokeEnded()
    {
        var stroke = new PenStroke();
        stroke.Next(10, 10, Touching());
        Assert.IsEmpty(stroke.Next(11.4, 10.4, Touching()));

        var frames = stroke.Next(12.6, 10.6, Hovering);

        Assert.HasCount(2, frames);
        Assert.AreEqual((PenFrameKind.Move, 13, 11, true), (frames[0].Kind, frames[0].X, frames[0].Y, frames[0].State.Contact));
        Assert.AreEqual(0.5, frames[0].State.Pressure);
        Assert.AreEqual((PenFrameKind.Up, 13, 11, false), (frames[1].Kind, frames[1].X, frames[1].Y, frames[1].State.Contact));
        Assert.AreEqual(PenFrameKind.Hover, stroke.Next(12.6, 10.6, Hovering).Single().Kind);
    }

    [TestMethod]
    public void Next_TapIsDownAndUp()
    {
        var stroke = new PenStroke();

        Assert.AreEqual(PenFrameKind.Down, stroke.Next(10, 10, Touching()).Single().Kind);
        Assert.AreEqual(PenFrameKind.Up, stroke.Next(10, 10, Hovering).Single().Kind);
    }

    [TestMethod]
    public void Next_ReportsPressureWithoutMoving()
    {
        var stroke = new PenStroke();
        stroke.Next(10, 10, Touching(0.2));

        var frame = stroke.Next(10.6, 10, Touching(0.4)).Single();

        Assert.AreEqual((10, 10, 0.4), (frame.X, frame.Y, frame.State.Pressure));
    }

    [TestMethod]
    public void Hold_CatchesUpWithARestingPen()
    {
        var stroke = new PenStroke();
        Assert.IsNull(stroke.Hold());
        stroke.Next(10, 10, Touching());
        stroke.Next(11.4, 10.6, Touching());

        Assert.AreEqual(new PenFrame(PenFrameKind.Move, 11, 11, Touching()), stroke.Hold());
        Assert.AreEqual(new PenFrame(PenFrameKind.Move, 11, 11, Touching()), stroke.Hold());

        stroke.Next(11.4, 10.6, Hovering);
        Assert.IsNull(stroke.Hold());
    }

    [TestMethod]
    public void Leave_LiftsFirst()
    {
        var stroke = new PenStroke();
        Assert.IsEmpty(stroke.Leave());
        stroke.Next(10, 10, Touching());
        stroke.Next(11.4, 10, Touching());

        var frames = stroke.Leave();

        CollectionAssert.AreEqual(
            new[] { PenFrameKind.Move, PenFrameKind.Up, PenFrameKind.Leave },
            frames.Select(frame => frame.Kind).ToArray());
        Assert.IsTrue(frames.All(frame => frame.X == 11));
        Assert.IsFalse(frames[^1].State.Contact);
        Assert.IsEmpty(stroke.Leave());
    }

    [TestMethod]
    public void Reset_BeginsWithANewContact()
    {
        var stroke = new PenStroke();
        stroke.Next(10, 10, Touching());

        stroke.Reset();

        Assert.IsFalse(stroke.InContact);
        Assert.AreEqual(PenFrameKind.Down, stroke.Next(11, 10, Touching()).Single().Kind);
    }
}
