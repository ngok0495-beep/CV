using Xunit;

public sealed class BookingCancellationPolicyTests
{
    [Fact]
    public void FeeChangesAt24HoursAndCancellationClosesAt2Hours()
    {
        var now = new DateTimeOffset(2026, 12, 29, 9, 0, 0, TimeSpan.Zero);
        Assert.Equal((0m, 100000m), BookingCancellation.Policy(100000, now.AddHours(24), now));
        Assert.Equal((10000m, 90000m), BookingCancellation.Policy(100000, now.AddHours(23), now));
        Assert.Equal((10000m, 90000m), BookingCancellation.Policy(100000, now.AddHours(2), now));
        Assert.Null(BookingCancellation.Policy(100000, now.AddHours(2).AddTicks(-1), now));
        Assert.Equal((0m, 1m), BookingCancellation.Policy(1, now.AddHours(3), now));
    }
}
