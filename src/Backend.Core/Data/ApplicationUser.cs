using Microsoft.AspNetCore.Identity;
using System.ComponentModel.DataAnnotations;

namespace Backend.Data;

public class ApplicationUser : IdentityUser<Guid>
{
    [MaxLength(200)]
    public string? FullName { get; set; }
}
