using Backend.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Users;

public class UsersService(UserManager<ApplicationUser> userManager)
{
    /// <summary>Người dùng đang hoạt động (không bị khoá), DTO không lộ trường nhạy cảm.</summary>
    public async Task<IReadOnlyList<UserListItemResponse>> ListActiveAsync(CancellationToken ct = default)
    {
        // Dùng cùng quy tắc LockoutEnd cho danh sách và cho tra cứu một người dùng.
        var users = await userManager.Users
            .AsNoTracking()
            .OrderBy(u => u.UserName)
            .ToListAsync(ct);

        var result = new List<UserListItemResponse>();
        foreach (var user in users)
        {
            if (!IsActive(user)) continue;
            var roles = await userManager.GetRolesAsync(user);
            result.Add(new UserListItemResponse
            {
                Id = user.Id,
                DisplayName = ResolveDisplayName(user),
                Roles = roles.OrderBy(r => r, StringComparer.Ordinal).ToList(),
                IsActive = true
            });
        }

        return result;
    }

    public async Task<ApplicationUser?> FindActiveByIdAsync(Guid userId, CancellationToken ct = default)
    {
        // Đọc thẳng từ DB, không dùng FindByIdAsync: bản EF đang theo dõi trong scope có thể giữ LockoutEnd cũ
        // nên người vừa bị khoá vẫn được coi là đang hoạt động.
        var user = await userManager.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null || !IsActive(user)) return null;
        return user;
    }

    /// <summary>
    /// Tên hiển thị không bao giờ là email đầy đủ (decision efa09653). Ưu tiên FullName; chưa có thì: UserName
    /// không phải email dùng nguyên; là email thì chỉ giữ tối đa 4 ký tự đầu của phần trước @ kèm "…".
    /// </summary>
    public static string ResolveDisplayName(ApplicationUser user)
    {
        if (!string.IsNullOrWhiteSpace(user.FullName)) return user.FullName.Trim();
        var name = user.UserName?.Trim();
        if (string.IsNullOrEmpty(name))
            return user.Id.ToString("N");
        var at = name.IndexOf('@');
        if (at < 0)
            return name;
        var local = name[..at];
        return local.Length == 0 ? user.Id.ToString("N") : local[..Math.Min(4, local.Length)] + "…";
    }

    public static bool IsActive(ApplicationUser user)
        => user.LockoutEnd is null || user.LockoutEnd <= DateTimeOffset.UtcNow;
}
