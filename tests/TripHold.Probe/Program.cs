using BusBooking.Contracts.Trip.V1;
using Grpc.Core;
using Grpc.Net.Client;

var key = Environment.GetEnvironmentVariable("INTERNAL_API_KEY") ?? throw new InvalidOperationException("INTERNAL_API_KEY required");
var address = Environment.GetEnvironmentVariable("TRIP_GRPC_URL") ?? "http://trip-api:50052";
using var channel = GrpcChannel.ForAddress(address);
var client = new SeatReservation.SeatReservationClient(channel);
var metadata = new Metadata { { "x-api-key", key } };
var tripId = Environment.GetEnvironmentVariable("TRIP_ID") ?? throw new InvalidOperationException("TRIP_ID required");
var mode = Environment.GetEnvironmentVariable("MODE") ?? "exercise";

if (mode == "verify-expiry")
{
    var operation = Environment.GetEnvironmentVariable("EXPIRY_OPERATION_ID") ?? throw new InvalidOperationException("EXPIRY_OPERATION_ID required");
    var reply = await client.GetHoldStatusAsync(new GetHoldStatusRequest { OperationId = operation }, metadata);
    Assert(reply.Status == "EXPIRED", "Expired hold status");
    Console.WriteLine("Trip gRPC expiry status passed.");
    return;
}

try
{
    await client.GetHoldStatusAsync(new GetHoldStatusRequest { OperationId = Guid.NewGuid().ToString() });
    throw new Exception("Missing service credential was accepted");
}
catch (RpcException error) when (error.StatusCode == StatusCode.Unauthenticated) { }

var baseBookingId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
var operationId = Guid.NewGuid().ToString();
var request = new HoldSeatsRequest
{
    OperationId = operationId, BookingId = baseBookingId.ToString(), TripId = tripId
};
request.SeatCodes.Add("A3");
var concurrent = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => client.HoldSeatsAsync(request, metadata).ResponseAsync));
Assert(concurrent.All(item => item.Status == "ACTIVE" && item.HoldId == concurrent[0].HoldId && item.TotalVnd == 200000),
    "Concurrent RPC retry created more than one hold");
var held = concurrent[0];
var status = await client.GetHoldStatusAsync(new GetHoldStatusRequest { OperationId = operationId }, metadata);
Assert(status.HoldId == held.HoldId && status.Status == "ACTIVE", "GetHoldStatus mismatch");
var changed = request.Clone();
changed.SeatCodes.Clear();
changed.SeatCodes.Add("A4");
try { await client.HoldSeatsAsync(changed, metadata); throw new Exception("Operation id accepted another payload"); }
catch (RpcException error) when (error.StatusCode == StatusCode.AlreadyExists) { }

var change = new ChangeHoldRequest { OperationId = operationId, HoldId = held.HoldId, BookingId = baseBookingId.ToString() };
Assert((await client.ReleaseHoldAsync(change, metadata)).Status == "RELEASED", "ReleaseHold failed");
Assert((await client.ReleaseHoldAsync(change, metadata)).Status == "RELEASED", "ReleaseHold retry is not idempotent");
try { await client.CommitHoldAsync(change, metadata); throw new Exception("Released hold was committed"); }
catch (RpcException error) when (error.StatusCode == StatusCode.FailedPrecondition) { }

var commitOperation = Guid.NewGuid().ToString();
var commitRequest = new HoldSeatsRequest
{
    OperationId = commitOperation, BookingId = (baseBookingId + 1).ToString(), TripId = tripId
};
commitRequest.SeatCodes.Add("A3");
var commitHold = await client.HoldSeatsAsync(commitRequest, metadata);
var commit = new ChangeHoldRequest { OperationId = commitOperation, HoldId = commitHold.HoldId, BookingId = (baseBookingId + 1).ToString() };
Assert((await client.CommitHoldAsync(commit, metadata)).Status == "COMMITTED", "CommitHold failed");
Assert((await client.CommitHoldAsync(commit, metadata)).Status == "COMMITTED", "CommitHold retry is not idempotent");

var expiryOperation = Guid.NewGuid().ToString();
var expiryRequest = new HoldSeatsRequest
{
    OperationId = expiryOperation, BookingId = (baseBookingId + 2).ToString(), TripId = tripId
};
expiryRequest.SeatCodes.Add("A4");
var expiryHold = await client.HoldSeatsAsync(expiryRequest, metadata);
Assert(expiryHold.Status == "ACTIVE", "Expiry setup failed");
Console.WriteLine("Trip gRPC auth, concurrent idempotency, ReleaseHold and CommitHold passed.");
Console.WriteLine($"EXPIRY_OPERATION_ID={expiryOperation}");
Console.WriteLine($"EXPIRY_HOLD_ID={expiryHold.HoldId}");

static void Assert(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
