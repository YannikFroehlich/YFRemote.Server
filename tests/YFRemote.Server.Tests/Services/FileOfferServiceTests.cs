using YFRemote.Server.Services;

namespace YFRemote.Server.Tests.Services;

[TestClass]
public sealed class FileOfferServiceTests
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"yfremote-offers-{Guid.NewGuid():N}");
    private readonly Clock clock = new();
    private FileOfferService offers = null!;

    [TestInitialize]
    public void SetUp()
    {
        Directory.CreateDirectory(directory);
        offers = new FileOfferService(clock);
    }

    [TestCleanup]
    public void CleanUp() => Directory.Delete(directory, recursive: true);

    [TestMethod]
    public void Offer_KeepsTheEarlierFilesUntilTheyExpire()
    {
        var first = offers.Offer(CreateFile("a.txt"));
        clock.Now += TimeSpan.FromMinutes(6);
        var second = offers.Offer(CreateFile("b.txt"));

        CollectionAssert.AreEqual(new[] { first, second }, offers.Current.ToArray());
        Assert.AreEqual(Path.Combine(directory, "a.txt"), offers.TryGetPath(first.Id));
        Assert.AreEqual(Path.Combine(directory, "b.txt"), offers.TryGetPath(second.Id));

        clock.Now += TimeSpan.FromMinutes(6);

        CollectionAssert.AreEqual(new[] { second }, offers.Current.ToArray());
        Assert.IsNull(offers.TryGetPath(first.Id));
    }

    [TestMethod]
    public void Offer_TheSameFileAgain_ReplacesTheEarlierOffer()
    {
        var path = CreateFile("a.txt");
        var first = offers.Offer(path);

        var second = offers.Offer(path);

        CollectionAssert.AreEqual(new[] { second }, offers.Current.ToArray());
        Assert.IsNull(offers.TryGetPath(first.Id));
    }

    [TestMethod]
    public void Offer_BeyondTheLimit_DropsTheOldest()
    {
        var all = Enumerable.Range(0, FileOfferService.MaxOffers + 1)
            .Select(number => offers.Offer(CreateFile($"{number}.txt")))
            .ToList();

        CollectionAssert.AreEqual(all.Skip(1).ToArray(), offers.Current.ToArray());
    }

    private string CreateFile(string name)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, name);
        return path;
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
