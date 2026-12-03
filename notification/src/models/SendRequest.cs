namespace Notification.Models;
public sealed record SendRequest(string? Channel, string? Recipient, string? Subject, string? Body);
