using Backend.Data;
using Backend.Modules.Crm.Customers.Infrastructure;
using Backend.Modules.PageMessage;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;
using Backend.Tests.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Backend.Modules.PageMessage.Application;
using Backend.Modules.PageMessage.Infrastructure;
using Backend.Modules.SocialChannel.Enums;
using Backend.Modules.Users.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Backend.Shared.SocialPublish;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>Bộ dựng test gửi tin: PostgreSQL thật, tài khoản đã ghép và đã bật gửi. Mỗi <see cref="Store"/> có DbContext riêng.</summary>
internal sealed class SendRig : IAsyncDisposable
{
    // 10:00 giờ Việt Nam, xa nửa đêm.
    public static readonly DateTimeOffset Morning = new(2026, 12, 14, 3, 0, 0, TimeSpan.Zero);
    public const string Uid = "send-uid";
    private readonly PostgresTestDatabase database;
    private readonly List<AppDbContext> contexts = [];

    private SendRig(PostgresTestDatabase database) => this.database = database;

    public Clock Clock { get; } = new(Morning);
    public ZaloPersonalSendOptions Options { get; } = new() { Mode = ZaloPersonalSendOptions.On };
    public ZaloCampaignOptions CampaignOptions { get; } = new() { Mode = ZaloCampaignOptions.On };
    public IZaloPersonalSendProtector Protector { get; set; } = NewProtector();
    public ZaloPersonalSendSignal Signal { get; } = new();
    public Guid Channel { get; private set; }
    public Guid Device { get; private set; }
    public Guid Minh { get; } = Guid.NewGuid();
    public Guid Ha { get; } = Guid.NewGuid();
    public Guid Lan { get; } = Guid.NewGuid();
    public DateTime Now => Clock.GetUtcNow().UtcDateTime;
    public string ConnectionString => database.ConnectionString;
    /// <summary>Thẻ máy của mỗi máy đã ghép, cho test đi qua HTTP.</summary>
    public Dictionary<Guid, string> DeviceTokens { get; } = [];

    public static IZaloPersonalSendProtector NewProtector() => new ZaloPersonalSendProtector(new EphemeralDataProtectionProvider());

    public static async Task<SendRig> CreateAsync()
    {
        var rig = new SendRig(await PostgresTestDatabase.CreateAsync());
        rig.Device = await rig.PairAsync();
        await rig.WriteAsync(async db =>
        {
            rig.Channel = await db.SocialChannels.Select(x => x.Id).SingleAsync();
            db.ZaloPersonalSendStates.Add(new ZaloPersonalSendStateModel { SocialChannelId = rig.Channel, Enabled = true });
            foreach (var (id, name) in new[] { (rig.Minh, "Minh"), (rig.Ha, "Ha"), (rig.Lan, "Lan") })
                db.Users.Add(new ApplicationUser { Id = id, UserName = name.ToLowerInvariant(), Email = $"{id:N}@test.local", FullName = name });
        });
        return rig;
    }

    /// <summary>Cấp vai trò cho một người dùng của bộ dựng; người chịu trách nhiệm chiến dịch phải có vai trò được gửi.</summary>
    public Task GrantAsync(Guid userId, string roleName = "ContentManager") => WriteAsync(async db =>
    {
        var role = await db.Roles.SingleOrDefaultAsync(x => x.Name == roleName);
        if (role is null)
            db.Roles.Add(role = new ApplicationRole { Id = Guid.NewGuid(), Name = roleName, NormalizedName = roleName.ToUpperInvariant() });
        if (!await db.UserRoles.AnyAsync(x => x.UserId == userId && x.RoleId == role.Id))
            db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = userId, RoleId = role.Id });
    });

    public AppDbContext NewDb()
    {
        var db = new AppDbContext(database.Options);
        lock (contexts) contexts.Add(db);
        return db;
    }

    public EfZaloPersonalSendStore Store() => Store(NewDb());

    public EfZaloPersonalSendStore Store(AppDbContext db)
    {
        return new EfZaloPersonalSendStore(db, Clock, Microsoft.Extensions.Options.Options.Create(Options),
            new ZaloPersonalSendLedger(db, Clock, Protector), Protector, Signal, new EfZaloPersonalStore(db, Clock),
            new EfPanelUserReader(db), Microsoft.Extensions.Options.Options.Create(CampaignOptions),
            new EfZaloCampaignCrmPort(db));
    }

    /// <summary>
    /// Giữ khoá hàng kênh, cho <paramref name="first"/> rồi <paramref name="second"/> xếp hàng chờ khoá, sau đó thả:
    /// PostgreSQL cấp khoá theo thứ tự xếp hàng nên bên tới trước chạy trước.
    /// <paramref name="hold"/>: giữ khoá khác thay cho khoá kênh, để dừng <paramref name="first"/> ở giữa việc của nó.
    /// </summary>
    public async Task<(TFirst, TSecond)> RaceAsync<TFirst, TSecond>(Func<Task<TFirst>> first, Func<Task<TSecond>> second,
        FormattableString? hold = null)
    {
        await using var holder = new AppDbContext(database.Options);
        await using var tx = await holder.Database.BeginTransactionAsync();
        await holder.Database.ExecuteSqlInterpolatedAsync(
            hold ?? $"SELECT \"Id\" FROM \"SocialChannels\" WHERE \"Id\" = {Channel} FOR UPDATE");
        var a = Task.Run(first);
        await BlockedAsync(1);
        var b = Task.Run(second);
        await BlockedAsync(2);
        await tx.RollbackAsync();
        return (await a, await b);
    }

    private async Task BlockedAsync(int count)
    {
        for (var i = 0; i < 1000; i++)
        {
            var blocked = await ReadAsync(db => db.Database.SqlQueryRaw<int>(
                "SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'")
                .SingleAsync());
            if (blocked >= count) return;
            await Task.Delay(10);
        }
        Assert.Fail($"Không thấy đủ {count} giao dịch chờ khoá kênh.");
    }

    public async Task WriteAsync(Func<AppDbContext, Task> change)
    {
        await using var db = new AppDbContext(database.Options);
        await change(db);
        await db.SaveChangesAsync();
    }

    public async Task<T> ReadAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        await using var db = new AppDbContext(database.Options);
        return await query(db);
    }

    /// <summary>Ghép thêm một máy vào đúng tài khoản.</summary>
    public async Task<Guid> PairAsync(string uid = Uid)
    {
        var store = new EfZaloPersonalStore(NewDb(), Clock);
        var code = await store.CreatePairingCodeAsync(Guid.NewGuid(), default);
        var paired = await store.PairAsync(code.Code, uid, "Tài khoản thử", "Máy", default);
        // Đồng hồ đứng yên: không thể tìm máy vừa ghép theo giờ tạo.
        var id = (await store.AuthenticateDeviceAsync(paired!.DeviceToken, default))!.DeviceId;
        DeviceTokens[id] = paired.DeviceToken;
        return id;
    }

    /// <summary>Tài khoản Zalo thứ hai, đã bật gửi, với một máy đã ghép.</summary>
    public async Task<(Guid Channel, Guid Device)> AddAccountAsync()
    {
        var device = await PairAsync("send-uid-2");
        var channel = await ReadAsync(async db => (await db.ZaloPersonalDevices.SingleAsync(x => x.Id == device)).SocialChannelId!.Value);
        await WriteAsync(db =>
        {
            db.ZaloPersonalSendStates.Add(new ZaloPersonalSendStateModel { SocialChannelId = channel, Enabled = true });
            return Task.CompletedTask;
        });
        return (channel, device);
    }

    /// <summary>Chat đang được nhận vào CRM.</summary>
    public async Task<Guid> ConversationAsync(string peer = "1001", bool group = false, (Guid Channel, Guid Device)? account = null)
    {
        var (channel, device) = account ?? (Channel, Device);
        var id = Guid.NewGuid();
        await WriteAsync(db =>
        {
            db.PageConversations.Add(new PageConversationModel
            {
                Id = id, SocialChannelId = channel, ExternalConversationId = (group ? "zalo-group:" : "zalo-direct:") + peer,
                ParticipantExternalId = peer, CreatedAt = Now,
            });
            db.ZaloPersonalSelectedChats.Add(new ZaloPersonalSelectedChatModel
            { SocialChannelId = channel, ThreadId = peer, IsGroup = group, Name = "Chat " + peer, SelectedAt = Now, SelectedByDeviceId = device });
            return Task.CompletedTask;
        });
        return id;
    }

    public async Task ReadyAsync(Guid? device = null, bool busy = false)
        => Assert.NotNull(await Store().BeginPollAsync(device ?? Device, busy, default));

    public async Task<Guid> SendAsync(Guid conversation, string text = "Dạ còn ạ", Guid? staff = null)
    {
        var reply = await Store().CreateAsync(conversation, Guid.NewGuid(), text, staff ?? Minh, default);
        Assert.NotNull(reply);
        Assert.Null(reply.Error);
        return reply.View!.Attempt!.Id;
    }

    /// <summary>Tiện ích của máy đang chạy bản này.</summary>
    public Task VersionAsync(string version, Guid? device = null) => WriteAsync(db => db.ZaloPersonalDevices
        .Where(x => x.Id == (device ?? Device)).ExecuteUpdateAsync(s => s.SetProperty(x => x.ExtensionVersion, version)));

    /// <summary>Tệp ảnh nhỏ nhất qua được bước kiểm; <paramref name="mark"/> để phân biệt ảnh này với ảnh khác.</summary>
    public static byte[] Jpeg(byte mark = 1) => [0xFF, 0xD8, 0xFF, 0xE0, .. Enumerable.Repeat(mark, 60)];

    public async Task<Guid> SendImageAsync(Guid conversation, string? text = null, byte mark = 1, Guid? staff = null)
    {
        var reply = await Store().CreateImageAsync(conversation, Guid.NewGuid(), text, new(Jpeg(mark), 640, 480), staff ?? Minh, default);
        Assert.NotNull(reply);
        Assert.Null(reply.Error);
        return reply.View!.Attempt!.Id;
    }

    /// <summary>Chèn thẳng một lượt chiến dịch đang chờ máy.</summary>
    /// <param name="backed">Không có <paramref name="itemId"/> thì dựng kèm chiến dịch và mục đang giao trỏ vào lượt.</param>
    public async Task<ZaloPersonalSendAttemptModel> CampaignAttemptAsync(Guid conversationId, string text, bool image = false, Guid? itemId = null,
        bool backed = true)
    {
        var campaign = !backed || itemId is not null ? null : new ZaloCampaignModel
        {
            Id = Guid.NewGuid(), SocialChannelId = Channel, RequestId = Guid.NewGuid(), Name = "Thử", Status = ZaloCampaignStatus.Active,
            Template = text, FallbackName = "bạn", HasImage = image, CreatorUserId = Minh, CreatorName = "Minh", AccountName = "TS1",
            SenderUserId = Minh, SenderName = "Minh", StartAt = Now, FromMinute = 0, ToMinute = 1440, CreatedAt = Now, UpdatedAt = Now,
        };
        if (campaign is not null)
        {
            itemId = Guid.NewGuid();
            await GrantAsync(Minh);
        }
        var last = await ReadAsync(db => db.ZaloPersonalSendAttempts.MaxAsync(x => (long?)x.ClientMessageId)) ?? 0;
        var attempt = new ZaloPersonalSendAttemptModel
        {
            Id = Guid.NewGuid(), SocialChannelId = Channel, PageConversationId = conversationId, RequestId = Guid.NewGuid(),
            Kind = image ? ZaloPersonalSendAttemptModel.ImageKind : ZaloPersonalSendAttemptModel.TextKind,
            EncryptedText = Protector.Protect(text), StaffUserId = Minh, StaffName = "Minh",
            ClientMessageId = Math.Max(Clock.GetUtcNow().ToUnixTimeMilliseconds(), last + 1),
            Status = ZaloPersonalSendStatus.Waiting, IsOpen = true, CreatedAt = Now, CampaignItemId = itemId, IsCampaign = true,
        };
        await WriteAsync(db =>
        {
            if (campaign is not null)
            {
                db.ZaloCampaigns.Add(campaign);
                db.ZaloCampaignItems.Add(new ZaloCampaignItemModel
                {
                    Id = itemId!.Value, CampaignId = campaign.Id, SocialChannelId = Channel, PageConversationId = conversationId,
                    Status = ZaloCampaignItemStatus.Sending, AttemptId = attempt.Id,
                });
            }
            db.ZaloPersonalSendAttempts.Add(attempt);
            if (image)
                db.ZaloPersonalSendImages.Add(new ZaloPersonalSendImageModel
                {
                    Id = Guid.NewGuid(), AttemptId = attempt.Id, Extension = "jpg", Width = 640, Height = 480, Size = Jpeg(9).Length,
                    EncryptedContent = Protector.Protect(Jpeg(9)),
                });
            return Task.CompletedTask;
        });
        return attempt;
    }

    public async Task<ZaloPersonalSendClaim> ClaimAsync(Guid? device = null, Guid? nonce = null)
    {
        var reply = await Store().ClaimAsync(device ?? Device, nonce ?? Guid.NewGuid(), default);
        Assert.NotNull(reply);
        Assert.Null(reply.Reason);
        return reply.Claim!;
    }

    public Task<ZaloPersonalSendAttemptModel> AttemptAsync(Guid id) => ReadAsync(db => db.ZaloPersonalSendAttempts.SingleAsync(x => x.Id == id));
    public Task<List<ZaloPersonalSendAttemptModel>> AttemptsAsync() => ReadAsync(db => db.ZaloPersonalSendAttempts.ToListAsync());
    public Task<int> AttemptCountAsync() => ReadAsync(db => db.ZaloPersonalSendAttempts.CountAsync());
    public Task<ZaloPersonalSendStateModel> StateAsync() => ReadAsync(db => db.ZaloPersonalSendStates.SingleAsync());
    public Task<List<PageMessageModel>> MessagesAsync(Guid conversation)
        => ReadAsync(db => db.PageMessages.Where(x => x.PageConversationId == conversation).ToListAsync());

    /// <summary>Báo cáo của máy chính; phải được nhận.</summary>
    public async Task ReportAsync(Guid nonce, string outcome, string? msgId = null, int? errorCode = null)
        => Assert.Equal(ZaloPersonalSendReportStatus.Ok,
            await Store().ReportAsync(Device, new(nonce, outcome, msgId, errorCode, null), default));

    /// <summary>Tiện ích thấy lại một tin của chat, qua đúng đường nhận tin.</summary>
    public async Task EchoAsync(Guid conversation, string msgId, string? text, DateTime? sentAt = null, bool self = true,
        string? photo = null)
    {
        var external = await ReadAsync(db => db.PageConversations.Where(x => x.Id == conversation).Select(x => x.ExternalConversationId).SingleAsync());
        var split = external.IndexOf(':');
        var peer = external[(split + 1)..];
        var results = await ReceiveAsync(Device, Uid,
        [
            new("message", msgId, peer, external.StartsWith("zalo-group:", StringComparison.Ordinal), self ? Uid : peer,
                self ? "Tài khoản thử" : "Khách", self, new DateTimeOffset(sentAt ?? Now).ToUnixTimeMilliseconds(), text, photo is null ? "text" : "chat.photo",
                photo is null ? null : [new("image", photo, null, null)], null)
        ]);
        Assert.Contains(Assert.Single(results).Status, new[] { "accepted", "duplicate" });
    }

    /// <summary>Một lô tin của một máy, qua đúng đường nhận tin.</summary>
    public async Task<IReadOnlyList<ZaloPersonalMessageResult>> ReceiveAsync(Guid device, string uid,
        IReadOnlyList<ZaloPersonalIncomingMessage?> messages, ILogger<EfZaloPersonalStore>? logger = null)
    {
        var db = NewDb();
        var ingestor = new PageMessageIngestor(db, null!, new NoAssignment(), new NoCustomers(),
            Microsoft.Extensions.Options.Options.Create(new SocialPublishOptions()), NullLogger<PageMessageService>.Instance, Clock,
            personalSend: new ZaloPersonalSendLedger(db, Clock, Protector));
        var results = await new EfZaloPersonalStore(db, Clock, ingestor, logger: logger).ReceiveMessagesAsync(device, uid, messages, default);
        Assert.NotNull(results);
        return results;
    }

    private sealed class NoAssignment : IConversationAssignmentPort
    {
        public Task<bool> TryAssignNewConversationAsync(Guid conversationId, CancellationToken ct) => Task.FromResult(false);
    }

    private sealed class NoCustomers : IConversationCustomerLinkPort
    {
        public Task<Guid> LinkParticipantAsync(SocialPlatform platform, Guid socialChannelId, string participantExternalId,
            string? participantName, string? avatarUrl, CancellationToken ct) => Task.FromResult(Guid.Empty);

        public Task SuggestPhonesFromMessageAsync(Guid customerId, string? messageText, Guid messageId, CancellationToken ct)
            => Task.CompletedTask;
    }

    /// <summary>Thay cho báo cáo của máy (chưa có ở bước này): chốt lượt đã nhận là "Đã gửi".</summary>
    public Task FinishAsync(Guid attempt) => WriteAsync(db => db.ZaloPersonalSendAttempts.Where(x => x.Id == attempt)
        .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, ZaloPersonalSendStatus.Sent).SetProperty(x => x.IsOpen, false)
            .SetProperty(x => x.SettledAt, Now)));

    public async ValueTask DisposeAsync()
    {
        foreach (var db in contexts) await db.DisposeAsync();
        await database.DisposeAsync();
    }
}
