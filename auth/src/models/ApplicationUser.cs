using Microsoft.AspNetCore.Identity;
namespace Auth.Models;
public sealed class ApplicationUser : IdentityUser<long>
{
    public string Role { get; set; } = "USER";
    public bool IsActive { get; set; } = true;
    public bool MustChangePassword { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
