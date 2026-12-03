using Microsoft.AspNetCore.Identity;
namespace Auth.Models;
public sealed class ApplicationUser : IdentityUser<long>
{
    public string Role { get; set; } = "CUSTOMER";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
