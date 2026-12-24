using BusBooking.Contracts.Booking.V1;
using Grpc.Core;
using Grpc.Net.Client;

var bookingId = long.Parse(Environment.GetEnvironmentVariable("BOOKING_ID")!);
var key = Environment.GetEnvironmentVariable("INTERNAL_API_KEY")!;
using var channel = GrpcChannel.ForAddress(Environment.GetEnvironmentVariable("BOOKING_GRPC_URL")
    ?? "http://booking-api:50053");
var client = new BookingQuery.BookingQueryClient(channel);
var headers = new Metadata { { "x-api-key", key } };
if (Environment.GetEnvironmentVariable("MODE") == "unavailable")
{
    try
    {
        await client.GetBookingSnapshotAsync(new GetBookingSnapshotRequest { BookingId = bookingId },
            headers, deadline: DateTime.UtcNow.AddSeconds(3));
        throw new Exception("Booking gRPC unexpectedly responded during the outage");
    }
    catch (RpcException error) when (error.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded) { }
    Console.WriteLine("Booking gRPC outage returned Unavailable or DeadlineExceeded within 3 seconds.");
    return;
}
var snapshot = await client.GetBookingSnapshotAsync(new GetBookingSnapshotRequest { BookingId = bookingId },
    headers, deadline: DateTime.UtcNow.AddSeconds(5));
if (snapshot.Status != "CONFIRMED" || snapshot.Seats.Count != 1 || snapshot.Seats[0].BookingItemId < 1)
    throw new Exception("Booking gRPC snapshot does not match confirmed booking");
try
{
    await client.GetPayableBookingAsync(new GetPayableBookingRequest
    {
        BookingId = bookingId, ActorId = snapshot.UserId
    }, headers, deadline: DateTime.UtcNow.AddSeconds(5));
    throw new Exception("Confirmed booking was incorrectly payable");
}
catch (RpcException error) when (error.StatusCode == StatusCode.FailedPrecondition) { }
try
{
    await client.GetBookingSnapshotAsync(new GetBookingSnapshotRequest { BookingId = bookingId },
        new Metadata { { "x-api-key", "invalid-key" } }, deadline: DateTime.UtcNow.AddSeconds(5));
    throw new Exception("Booking gRPC accepted an invalid key");
}
catch (RpcException error) when (error.StatusCode == StatusCode.Unauthenticated) { }
try
{
    await client.GetBookingSnapshotAsync(new GetBookingSnapshotRequest { BookingId = bookingId },
        headers, deadline: DateTime.UtcNow.AddMilliseconds(-1));
    throw new Exception("Booking gRPC ignored the expired deadline");
}
catch (RpcException error) when (error.StatusCode == StatusCode.DeadlineExceeded) { }
Console.WriteLine($"Booking gRPC snapshot, payable guard and authentication passed for booking {bookingId}.");
