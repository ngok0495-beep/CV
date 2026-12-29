using Xunit;

public sealed class TripSalePolicyTests
{
    [Fact]
    public void VietnamCalendarDayStartsOnPreviousUtcDay()
    {
        var start = TripSalePolicy.VietnamDayStartUtc(new DateOnly(2027, 1, 1));
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 17, 0, 0, TimeSpan.Zero), start);
        Assert.Equal(TimeSpan.FromMinutes(40), TripSalePolicy.HoldDuration);
        Assert.True(TripSalePolicy.RequiresAcceptedAssignment);
    }
}
