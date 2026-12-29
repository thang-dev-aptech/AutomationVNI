using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Backend.Tests.ZaloPersonal;

/// <summary>Bộ dựng test danh sách bạn bè, trên <see cref="SendRig"/>. Mỗi lời gọi kho dùng một DbContext riêng.</summary>
internal sealed class PeopleRig : IAsyncDisposable
{
    private PeopleRig(SendRig send) => Send = send;

    public SendRig Send { get; }

    public static async Task<PeopleRig> CreateAsync() => new(await SendRig.CreateAsync());

    public EfZaloPersonalPeopleStore Store() => new(Send.NewDb(), Send.Clock);

    public EfZaloPersonalStore Personal() => new(Send.NewDb(), Send.Clock);

    public Task<ZaloPersonalShareReply> ShareAsync(bool agree, long? version, Guid? device = null, string uid = SendRig.Uid)
        => Store().SetShareAsync(device ?? Send.Device, uid, agree, version, default);

    public Task<ZaloPersonalShareState?> StateAsync(Guid? device = null, string uid = SendRig.Uid)
        => Store().GetShareAsync(device ?? Send.Device, uid, default);

    public Task AddPersonAsync(Guid channel, string zaloUserId = "2001") => Send.WriteAsync(db =>
    {
        db.ZaloPersonalPeople.Add(new ZaloPersonalPersonModel
        {
            Id = Guid.NewGuid(), SocialChannelId = channel, ZaloUserId = zaloUserId, Name = "Người thử",
            SearchName = "nguoi thu", IsFriend = true, UpdatedAt = Send.Now
        });
        return Task.CompletedTask;
    });

    public Task<int> PeopleCountAsync(Guid channel)
        => Send.ReadAsync(db => db.ZaloPersonalPeople.CountAsync(x => x.SocialChannelId == channel));

    public Task<ZaloPersonalPeopleShareModel?> RowAsync(Guid channel)
        => Send.ReadAsync(db => db.ZaloPersonalPeopleShares.SingleOrDefaultAsync(x => x.SocialChannelId == channel));

    public Task<int> AuditCountAsync(string action)
        => Send.ReadAsync(db => db.ZaloPersonalAuditEntries.CountAsync(x => x.Action == action));

    /// <summary>Người dùng có vai trò Admin, để gọi được hai việc xoá.</summary>
    public async Task<Guid> AdminAsync()
    {
        var id = Guid.NewGuid();
        await Send.WriteAsync(db =>
        {
            var role = new ApplicationRole { Id = Guid.NewGuid(), Name = "Admin", NormalizedName = "ADMIN" };
            db.Roles.Add(role);
            db.Users.Add(new ApplicationUser { Id = id, UserName = "quantri", Email = "quantri@test.local", FullName = "Quản trị" });
            db.UserRoles.Add(new Microsoft.AspNetCore.Identity.IdentityUserRole<Guid> { UserId = id, RoleId = role.Id });
            return Task.CompletedTask;
        });
        return id;
    }

    public ValueTask DisposeAsync() => Send.DisposeAsync();
}
