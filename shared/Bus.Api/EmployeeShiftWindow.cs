using System.Text.Json.Serialization;

namespace Bus.Api;

public sealed record EmployeeShiftWindow(
    [property: JsonPropertyName("shift_id")] long ShiftId,
    [property: JsonPropertyName("employee_id")] long EmployeeId,
    [property: JsonPropertyName("operator_id")] long OperatorId,
    [property: JsonPropertyName("starts_at")] DateTimeOffset StartsAt,
    [property: JsonPropertyName("ends_at")] DateTimeOffset EndsAt);
