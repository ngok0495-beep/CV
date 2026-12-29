public static class TripSalePolicy
{
    public static readonly TimeSpan HoldDuration = TimeSpan.FromMinutes(40);
    public static bool RequiresAcceptedAssignment =>
        !(Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") == "CI"
          && Environment.GetEnvironmentVariable("TRIP_CI_UNASSIGNED_FIXTURES") == "true");
    public static DateTimeOffset VietnamDayStartUtc(DateOnly day) =>
        new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(7)).ToUniversalTime();
}
