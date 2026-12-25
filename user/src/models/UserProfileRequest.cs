using System.Text.Json.Serialization;

namespace User.Models;

public sealed record UserProfileRequest(
    long Id,
    string? Email,
    string? Phone,
    [property: JsonPropertyName("full_name")] string? FullName,
    string? Role);

public sealed record UserProfileUpdateRequest(
    string? Phone,
    string? Address,
    [property: JsonPropertyName("full_name")] string? FullName);
