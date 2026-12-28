using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

/// <summary>Gửi ảnh: mã A1–A18 là tiêu chí trong docs/superpowers/specs/2026-12-28-zalo-gui-anh-design.md.</summary>
public sealed class ZaloPersonalSendImageTests : IAsyncLifetime
{
    private const string Photo = "https://photo.zdn.vn/a.jpg", Thumb = "https://photo.zdn.vn/a-nho.jpg";
    private SendRig rig = null!;
    private int peers = 5000;

    public async Task InitializeAsync()
    {
        rig = await SendRig.CreateAsync();
        await rig.VersionAsync("1.18.0");
    }

    public async Task DisposeAsync() => await rig.DisposeAsync();

    private static TimeSpan Seconds(double value) => TimeSpan.FromSeconds(value);
    private Task<Guid> NewConversationAsync() => rig.ConversationAsync((peers++).ToString());
    private Task<int> ImagesAsync(Guid? attempt = null)
        => rig.ReadAsync(db => db.ZaloPersonalSendImages.CountAsync(x => attempt == null || x.AttemptId == attempt));
    private Task<byte[]?> DownloadAsync(Guid nonce, Guid? device = null) => rig.Store().GetImageAsync(device ?? rig.Device, nonce, default);
    private Task SettleAsync() => rig.Store().SettleAsync(rig.Channel, default);

    private async Task<string?> CreateErrorAsync(Guid conversation, byte[] content, string? text = null, int width = 640, int height = 480)
        => (await rig.Store().CreateImageAsync(conversation, Guid.NewGuid(), text, new(content, width, height), rig.Minh, default))!.Error;

    private async Task<(Guid Id, Guid Nonce)> ClaimedAsync(Guid conversation, string? text = null, byte mark = 1)
    {
        await rig.ReadyAsync();
        var id = await rig.SendImageAsync(conversation, text, mark);
        rig.Clock.Advance(Seconds(10));
        var nonce = Guid.NewGuid();
        Assert.NotNull((await rig.ClaimAsync(nonce: nonce)).Image);
        return (id, nonce);
    }

    private async Task ReportAsync(Guid nonce, string outcome, string? msgId = null, string? reason = null, string? photo = null, string? thumb = null)
        => Assert.Equal(ZaloPersonalSendReportStatus.Ok,
            await rig.Store().ReportAsync(rig.Device, new(nonce, outcome, msgId, null, reason, photo, thumb), default));

    private Task<int> RevokeAsync(DateTime? at)
        => rig.ReadAsync(db => db.ZaloPersonalDevices.Where(x => x.Id == rig.Device).ExecuteUpdateAsync(x => x.SetProperty(d => d.RevokedAt, at)));

    private static byte[] Png() => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. new byte[20]];
    private static byte[] Webp() => [.. "RIFF"u8, 1, 2, 3, 4, .. "WEBP"u8, .. new byte[20]];

    [Theory]
    [InlineData(null, "")]
    [InlineData("   ", "")]
    [InlineData("  Mẫu mới ạ ", "Mẫu mới ạ")]
    public async Task ImageAttemptIsStoredEncryptedAndHandedToTheMachine(string? text, string caption)       // A1
    {
        var c = await NewConversationAsync();
        await rig.ReadyAsync();
        var request = Guid.NewGuid();
        var view = (await rig.Store().CreateImageAsync(c, request, text, new(SendRig.Jpeg(), 640, 480), rig.Minh, default))!.View!;
        Assert.True(view.ImageReady);
        Assert.Equal(("image", caption, "cho-may"), (view.Attempt!.Kind, view.Attempt.Text, view.Attempt.Status));

        // Cùng requestId (mạng rớt rồi bấm lại): vẫn một lượt, một ảnh.
        var again = await rig.Store().CreateImageAsync(c, request, text, new(SendRig.Jpeg(), 640, 480), rig.Minh, default);
        Assert.Equal(view.Attempt.Id, again!.View!.Attempt!.Id);
        Assert.Equal((1, 1), (await rig.AttemptCountAsync(), await ImagesAsync()));

        var stored = await rig.ReadAsync(db => db.ZaloPersonalSendImages.SingleAsync());
        Assert.True(stored.EncryptedContent.AsSpan().IndexOf(SendRig.Jpeg().AsSpan(3, 20)) < 0);

        var nonce = Guid.NewGuid();
        var claim = await rig.ClaimAsync(nonce: nonce);
        Assert.Equal(new ZaloPersonalSendClaimImage("jpg", 640, 480, SendRig.Jpeg().Length), claim.Image);
        Assert.Equal((caption, 80_000), (claim.Text, claim.TtlMs));
        Assert.Equal(SendRig.Jpeg(), await DownloadAsync(nonce));
    }

    [Fact]
    public async Task OnlyRealImagesAreAccepted()       // A2
    {
        var c = await NewConversationAsync();
        await rig.ReadyAsync();
        byte[] gif = [.. "GIF89a"u8, .. new byte[20]], html = Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>");
        var big = new byte[ZaloPersonalSendRules.MaxImageBytes + 1];
        SendRig.Jpeg().CopyTo(big, 0);
        foreach (var bad in new[] { gif, html, [], [0xFF, 0xD8, 0xFF], big }) Assert.Equal("sai-anh", await CreateErrorAsync(c, bad));
        foreach (var (w, h) in new[] { (0, 480), (640, 0), (-1, 480), (30_001, 480) })
            Assert.Equal("sai-anh", await CreateErrorAsync(c, SendRig.Jpeg(), width: w, height: h));
        Assert.Equal("sai-noi-dung", await CreateErrorAsync(c, SendRig.Jpeg(), new string('a', 2001)));
        Assert.Equal((0, 0), (await rig.AttemptCountAsync(), await ImagesAsync()));

        Assert.Equal("png", ZaloPersonalSendRules.ImageExtension(new(Png(), 1, 1)));
        Assert.Equal("webp", ZaloPersonalSendRules.ImageExtension(new(Webp(), 1, 1)));
        Assert.Null(await CreateErrorAsync(c, big[..ZaloPersonalSendRules.MaxImageBytes]));
    }

    [Theory]
    [InlineData("1.17.1")]
    [InlineData(null)]
    public async Task AnOldMachineSendsTextOnly(string? version)       // A3, A4
    {
        var (photo, text) = (await NewConversationAsync(), await NewConversationAsync());
        await rig.ReadyAsync();
        var image = await rig.SendImageAsync(photo);

        await rig.VersionAsync(version!);
        Assert.False((await rig.Store().BeginPollAsync(rig.Device, false, default))!.Images);
        Assert.Null(await rig.Store().GetWorkDelayAsync(rig.Channel, false, default));
        Assert.NotNull(await rig.Store().GetWorkDelayAsync(rig.Channel, true, default));
        var refused = await rig.Store().ClaimAsync(rig.Device, Guid.NewGuid(), default);
        Assert.Null(refused!.Claim);

        Assert.Equal("ban-cu-anh", await CreateErrorAsync(text, SendRig.Jpeg()));
        Assert.False((await rig.Store().GetViewAsync(text, default))!.ImageReady);
        rig.Clock.Advance(Seconds(1));
        var words = await rig.SendAsync(text);
        Assert.NotNull(await rig.Store().GetWorkDelayAsync(rig.Channel, false, default));
        var claim = await rig.ClaimAsync();
        Assert.Null(claim.Image);
        Assert.Equal(ZaloPersonalSendStatus.Claimed, (await rig.AttemptAsync(words)).Status);
        Assert.Equal(ZaloPersonalSendStatus.Waiting, (await rig.AttemptAsync(image)).Status);
        Assert.Equal(1, await ImagesAsync(image));
    }

    [Fact]
    public async Task ANewerMachineOfTheSameAccountMakesImagesPossible()       // A3
    {
        var c = await NewConversationAsync();
        await rig.VersionAsync("1.17.1");
        await rig.ReadyAsync();
        var second = await rig.PairAsync();
        await rig.VersionAsync("1.18.0", second);
        // Bản mới nhưng chưa hỏi việc thì chưa tính là sẵn sàng.
        Assert.Equal("ban-cu-anh", await CreateErrorAsync(c, SendRig.Jpeg()));
        await rig.ReadyAsync(second);
        Assert.Null(await CreateErrorAsync(c, SendRig.Jpeg()));
    }

    [Fact]
    public async Task OnlyTheHolderDownloadsAndOnlyWhileHolding()       // A5
    {
        var c = await NewConversationAsync();
        await rig.ReadyAsync();
        var second = await rig.PairAsync();
        var (_, stranger) = await rig.AddAccountAsync();
        await rig.SendImageAsync(c);
        Assert.Null(await DownloadAsync(Guid.Empty));
        var nonce = Guid.NewGuid();
        await rig.ClaimAsync(nonce: nonce);
        Assert.Null(await DownloadAsync(nonce, second));
        Assert.Null(await DownloadAsync(nonce, stranger));
        Assert.Null(await DownloadAsync(Guid.NewGuid()));
        Assert.NotNull(await DownloadAsync(nonce));
        await ReportAsync(nonce, "unknown");
        Assert.Null(await DownloadAsync(nonce));
    }

    [Theory]
    [InlineData("sent", "da-gui")]
    [InlineData("not-sent", "chua-gui")]
    [InlineData("cancel", "chua-gui")]
    [InlineData("expire", "chua-gui")]
    [InlineData("off", "chua-gui")]
    [InlineData("confirm", "da-gui")]
    [InlineData("echo", "da-gui")]
    public async Task AFinishedAttemptKeepsNoImage(string how, string status)       // A6
    {
        var c = await NewConversationAsync();
        Guid id;
        if (how is "cancel" or "expire" or "off")
        {
            await rig.ReadyAsync();
            id = await rig.SendImageAsync(c);
            Assert.Equal(1, await ImagesAsync(id));
            if (how == "cancel") Assert.Null((await rig.Store().CancelAsync(id, rig.Minh, default))!.Error);
            else if (how == "off") Assert.True(await rig.Store().SetSwitchAsync(rig.Channel, false, rig.Ha, default));
            else
            {
                rig.Clock.Advance(TimeSpan.FromMinutes(6));
                await SettleAsync();
            }
        }
        else
        {
            (id, var nonce) = await ClaimedAsync(c);
            if (how == "sent") await ReportAsync(nonce, "sent", "9001", photo: Photo);
            else if (how == "not-sent") await ReportAsync(nonce, "not-sent", reason: "loi-tai-anh");
            else
            {
                await ReportAsync(nonce, "unknown", how == "echo" ? "9001" : null);
                if (how == "confirm")
                {
                    Assert.Equal(1, await ImagesAsync(id)); // "Chưa rõ" còn giữ để "Gửi lại"
                    Assert.Null((await rig.Store().ConfirmAsync(id, rig.Ha, default))!.Error);
                }
                else
                {
                    await ReportAsync(nonce, "sent", "9001");
                    await rig.EchoAsync(c, "9001", null, photo: Photo);
                }
            }
        }
        Assert.Equal(status, (await rig.Store().GetViewAsync(c, default))!.Attempt!.Status);
        Assert.Equal(0, await ImagesAsync(id));
    }

    [Fact]
    public async Task AnUnclearImageIsForgottenAfterADay()       // A6
    {
        var c = await NewConversationAsync();
        var (id, nonce) = await ClaimedAsync(c, "Mẫu mới");
        await ReportAsync(nonce, "unknown");
        rig.Clock.Advance(TimeSpan.FromHours(23));
        await SettleAsync();
        Assert.Equal(1, await ImagesAsync(id));
        rig.Clock.Advance(TimeSpan.FromHours(2));
        Assert.Contains(rig.Channel, await rig.Store().ListDueChannelsAsync(default));
        await SettleAsync();
        Assert.Equal((0, false), (await ImagesAsync(id), (await rig.AttemptAsync(id)).IsOpen));
    }

    [Fact]
    public async Task UploadFailureIsNotSentAndDoesNotPauseTheAccount()       // A13, phần CRM
    {
        for (var i = 0; i < 4; i++)
        {
            var c = await NewConversationAsync();
            var (id, nonce) = await ClaimedAsync(c);
            await ReportAsync(nonce, "not-sent", reason: "loi-tai-anh");
            var row = await rig.AttemptAsync(id);
            Assert.Equal((ZaloPersonalSendStatus.NotSent, "loi-tai-anh"), (row.Status, row.Reason));
            Assert.Empty(await rig.MessagesAsync(c));
        }
        Assert.Equal("san-sang", (await rig.Store().GetViewAsync(await NewConversationAsync(), default))!.Mode);
    }

    [Fact]
    public async Task ResendMovesTheImageToTheNewAttempt()       // A7
    {
        var c = await NewConversationAsync();
        var (old, nonce) = await ClaimedAsync(c, "Mẫu mới", mark: 7);
        await ReportAsync(nonce, "unknown");
        rig.Clock.Advance(Seconds(20));
        await rig.ReadyAsync();
        var reply = await rig.Store().ResendAsync(old, Guid.NewGuid(), rig.Ha, default);
        Assert.Null(reply!.Error);
        var id = reply.View!.Attempt!.Id;
        Assert.NotEqual(old, id);
        Assert.Equal(("image", "Mẫu mới"), (reply.View.Attempt.Kind, reply.View.Attempt.Text));
        Assert.Equal((0, 1), (await ImagesAsync(old), await ImagesAsync(id)));
        var next = Guid.NewGuid();
        Assert.Equal("Mẫu mới", (await rig.ClaimAsync(nonce: next)).Text);
        Assert.Equal(SendRig.Jpeg(7), await DownloadAsync(next));
        Assert.Null(await DownloadAsync(nonce));
    }

    [Fact]
    public async Task ResendWaitsForAMachineThatSendsImages()       // A3, A7
    {
        var c = await NewConversationAsync();
        var (old, nonce) = await ClaimedAsync(c);
        await ReportAsync(nonce, "unknown");
        await rig.VersionAsync("1.17.1");
        await rig.ReadyAsync();
        Assert.Equal("ban-cu-anh", (await rig.Store().ResendAsync(old, Guid.NewGuid(), rig.Ha, default))!.Error);
        Assert.Equal((1, 1), (await rig.AttemptCountAsync(), await ImagesAsync(old)));
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(true, "Mẫu mới")]
    [InlineData(false, null)]
    [InlineData(false, "Mẫu mới")]
    public async Task SentImageIsOneRowWithTheImage(bool reportFirst, string? caption)       // A8
    {
        var c = await NewConversationAsync();
        var (id, nonce) = await ClaimedAsync(c, caption);
        if (!reportFirst) await rig.EchoAsync(c, "9001", caption, photo: Photo);
        await ReportAsync(nonce, "sent", "9001", photo: Photo, thumb: Thumb);
        if (reportFirst) await rig.EchoAsync(c, "9001", caption, photo: Photo);
        var row = Assert.Single(await rig.MessagesAsync(c));
        Assert.Equal(("9001", caption, true), (row.ExternalMessageId, row.Text, row.IsFromPage));
        var item = JsonDocument.Parse(row.AttachmentsJson!).RootElement[0];
        Assert.Equal(("image", Photo), (item.GetProperty("type").GetString(), item.GetProperty("payload").GetProperty("url").GetString()));
        var attempt = await rig.AttemptAsync(id);
        Assert.Equal((ZaloPersonalSendStatus.Sent, row.Id), (attempt.Status, attempt.MessageId));
        Assert.Equal(0, await ImagesAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("javascript:alert(1)")]
    public async Task WithoutAnAddressTheRowWaitsForTheEcho(string? photo)       // A8
    {
        var c = await NewConversationAsync();
        var (id, nonce) = await ClaimedAsync(c, "Mẫu mới");
        await ReportAsync(nonce, "sent", "9001", photo: photo);
        Assert.Empty(await rig.MessagesAsync(c));
        await rig.EchoAsync(c, "9001", "Mẫu mới", photo: Photo);
        var row = Assert.Single(await rig.MessagesAsync(c));
        Assert.Contains(Photo, row.AttachmentsJson);
        Assert.Equal(row.Id, (await rig.AttemptAsync(id)).MessageId);
    }

    [Fact]
    public async Task ImagesHaveLongerToReport()       // A9
    {
        var c = await NewConversationAsync();
        var (id, _) = await ClaimedAsync(c);
        rig.Clock.Advance(Seconds(119));
        await SettleAsync();
        Assert.Equal(ZaloPersonalSendStatus.Claimed, (await rig.AttemptAsync(id)).Status);
        // Trong lúc đó không lượt nào khác được giao.
        await rig.ReadyAsync();
        await rig.SendAsync(await NewConversationAsync());
        Assert.Null((await rig.Store().ClaimAsync(rig.Device, Guid.NewGuid(), default))!.Claim);
        rig.Clock.Advance(Seconds(2));
        await SettleAsync();
        Assert.Equal(ZaloPersonalSendStatus.Unknown, (await rig.AttemptAsync(id)).Status);
    }

    [Fact]
    public async Task AMachineBusyWithAnImageStillCountsAsReady()       // A9, I6
    {
        // Máy không hỏi chờ trong lúc đưa ảnh lên; mạng chậm thì lâu hơn mốc 40 giây.
        var (_, nonce) = await ClaimedAsync(await NewConversationAsync());
        var other = await NewConversationAsync();
        rig.Clock.Advance(Seconds(100));
        var view = (await rig.Store().GetViewAsync(other, default))!;
        Assert.Equal(("san-sang", true), (view.Mode, view.ImageReady));
        var text = await rig.SendAsync(other);
        await SettleAsync();
        Assert.Equal(ZaloPersonalSendStatus.Waiting, (await rig.AttemptAsync(text)).Status);
        // Có kết quả rồi mà máy không hỏi chờ lại thì không còn là sẵn sàng.
        await ReportAsync(nonce, "sent", "9001", photo: Photo);
        Assert.NotEqual("san-sang", (await rig.Store().GetViewAsync(await NewConversationAsync(), default))!.Mode);
    }

    [Fact]
    public async Task ARevokedOrSilentMachineIsNotReadyBecauseOfItsImage()       // A9
    {
        await ClaimedAsync(await NewConversationAsync());
        var other = await NewConversationAsync();
        rig.Clock.Advance(Seconds(60));
        await RevokeAsync(rig.Now);
        Assert.NotEqual("san-sang", (await rig.Store().GetViewAsync(other, default))!.Mode);
        await RevokeAsync(null);
        Assert.Equal("san-sang", (await rig.Store().GetViewAsync(other, default))!.Mode);
        rig.Clock.Advance(Seconds(61));
        Assert.NotEqual("san-sang", (await rig.Store().GetViewAsync(other, default))!.Mode);
        // Lượt chữ đang giữ không kéo dài mốc 40 giây.
        await SettleAsync();
        await rig.ReadyAsync();
        await rig.SendAsync(other);
        rig.Clock.Advance(Seconds(10));
        await rig.ReadyAsync();
        await rig.ClaimAsync(nonce: Guid.NewGuid());
        rig.Clock.Advance(Seconds(41));
        Assert.NotEqual("san-sang", (await rig.Store().GetViewAsync(await NewConversationAsync(), default))!.Mode);
    }

    [Fact]
    public async Task TheGapStartsWhenTheImageIsDone()       // A10
    {
        var (first, second) = (await NewConversationAsync(), await NewConversationAsync());
        var (_, nonce) = await ClaimedAsync(first);
        rig.Clock.Advance(Seconds(40));
        await ReportAsync(nonce, "sent", "9001", photo: Photo);
        await rig.ReadyAsync();
        await rig.SendAsync(second);
        Assert.Equal(Seconds(10), await rig.Store().GetWorkDelayAsync(rig.Channel, true, default));
        rig.Clock.Advance(Seconds(9));
        Assert.Null((await rig.Store().ClaimAsync(rig.Device, Guid.NewGuid(), default))!.Claim);
        rig.Clock.Advance(Seconds(1));
        await rig.ClaimAsync();
    }

    [Fact]
    public async Task TheSameCustomerWaitsThreeSecondsAfterAnImage()       // A10
    {
        var c = await NewConversationAsync();
        var (_, nonce) = await ClaimedAsync(c);
        rig.Clock.Advance(Seconds(40));
        await ReportAsync(nonce, "sent", "9001", photo: Photo);
        await rig.ReadyAsync();
        await rig.SendAsync(c);
        Assert.Equal(Seconds(3), await rig.Store().GetWorkDelayAsync(rig.Channel, true, default));
    }

    [Theory]
    [InlineData(null, "[Hình ảnh]")]
    [InlineData("Mẫu mới", "[Hình ảnh] Mẫu mới")]
    public async Task AnUnclearImageIsMatchedOnlyAfterStaffConfirm(string? caption, string temporary)       // A11
    {
        var c = await NewConversationAsync();
        var (id, nonce) = await ClaimedAsync(c, caption);
        await ReportAsync(nonce, "unknown");
        rig.Clock.Advance(Seconds(5));
        await rig.EchoAsync(c, "9002", caption, photo: Photo);
        Assert.Equal(ZaloPersonalSendStatus.Unknown, (await rig.AttemptAsync(id)).Status);

        await rig.Store().ConfirmAsync(id, rig.Ha, default);
        var row = Assert.Single(await rig.MessagesAsync(c), x => !x.IsDeleted);
        Assert.Equal("9002", row.ExternalMessageId);
        Assert.Equal(row.Id, (await rig.AttemptAsync(id)).MessageId);

        // Xác nhận trước, tin thật tới sau: dòng tạm được thay.
        var later = await NewConversationAsync();
        (id, nonce) = await ClaimedAsync(later, caption);
        await ReportAsync(nonce, "unknown");
        await rig.Store().ConfirmAsync(id, rig.Ha, default);
        Assert.Equal(temporary, Assert.Single(await rig.MessagesAsync(later)).Text);
        await rig.EchoAsync(later, "9003", "Tin chữ khác");
        await rig.EchoAsync(later, "9004", caption, photo: Photo);
        Assert.Equal(["9003", "9004"], (await rig.MessagesAsync(later)).Where(x => !x.IsDeleted).Select(x => x.ExternalMessageId).Order());
        Assert.Equal((await rig.MessagesAsync(later)).Single(x => x.ExternalMessageId == "9004").Id, (await rig.AttemptAsync(id)).MessageId);
    }

    [Fact]
    public async Task ImageRequestsOverHttp()       // A2, A16, A18
    {
        const string peer = "7300000000000000031", secret = "CHUKEM-KHONG-DUOC-GHI-4417";
        await using var app = await SendApp.StartAsync();
        await app.Rig.VersionAsync("1.18.0");
        var c = await app.Rig.ConversationAsync(peer);
        await app.Rig.ReadyAsync();
        var mark = Encoding.ASCII.GetBytes("ANH-KHONG-DUOC-GHI-5521");
        byte[] picture = [.. SendRig.Jpeg(), .. mark];
        var path = $"{SendApp.Base}/conversations/{c}/image";

        async Task<(int Status, string Body)> PostAsync(string? token, byte[]? file, object? requestId = null)
        {
            using var form = new MultipartFormDataContent
            {
                { new StringContent((requestId ?? Guid.NewGuid()).ToString()!), "requestId" }, { new StringContent(secret), "text" },
                { new StringContent("640"), "width" }, { new StringContent("480"), "height" },
            };
            if (file is not null) form.Add(new ByteArrayContent(file), "image", "ten-tep-rieng-tu.jpg");
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = form };
            if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await app.Client.SendAsync(request);
            return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        Assert.Equal(401, (await PostAsync(null, picture)).Status);
        Assert.Equal(401, (await PostAsync(app.Machine, picture)).Status);
        Assert.Equal(403, (await PostAsync(app.Outsider, picture)).Status);
        Assert.Equal(400, (await PostAsync(app.Minh, null)).Status);
        Assert.Equal(400, (await PostAsync(app.Minh, [])).Status);
        Assert.Equal(400, (await PostAsync(app.Minh, picture, Guid.Empty)).Status);
        var fake = await PostAsync(app.Minh, "<html>không phải ảnh</html>"u8.ToArray());
        Assert.Contains("sai-anh", fake.Body);
        var huge = await PostAsync(app.Minh, new byte[ZaloPersonalSendRules.MaxImageBytes + 200_000]);
        Assert.InRange(huge.Status, 400, 413);
        Assert.Equal(0, await app.Rig.AttemptCountAsync());

        var made = await PostAsync(app.Minh, picture);
        Assert.True(made.Status == 200, made.Body);
        Assert.Contains("\"kind\":\"image\"", made.Body);

        var nonce = Guid.NewGuid();
        var claim = await app.ClaimAsync(nonce);
        Assert.Equal(200, claim.Status);
        var download = $"{SendApp.Base}/image";
        foreach (var token in new[] { null, app.Admin, app.Minh })
            Assert.Equal(401, (await app.CallAsync(HttpMethod.Post, download, token, new { nonce })).Status);
        Assert.Equal(404, (await app.CallAsync(HttpMethod.Post, download, app.Machine, new { nonce = Guid.NewGuid() })).Status);
        using (var response = await app.SendAsync(HttpMethod.Post, download, app.Machine, new { nonce }))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl!.NoStore);
            Assert.Equal("application/octet-stream", response.Content.Headers.ContentType!.MediaType);
            Assert.Equal(picture, await response.Content.ReadAsByteArrayAsync());
        }
        var result = await app.CallAsync(HttpMethod.Post, $"{SendApp.Base}/result", app.Machine,
            new { nonce, outcome = "sent", msgId = "9001", photoUrl = Photo, thumbUrl = Thumb });
        Assert.Equal(200, result.Status);
        Assert.Contains(Photo, Assert.Single(await app.Rig.MessagesAsync(c)).AttachmentsJson);

        string[] hidden = [secret, peer, "ANH-KHONG-DUOC-GHI", "ten-tep-rieng-tu", Convert.ToBase64String(mark)[..20], Photo, app.Machine];
        var leaked = app.Logs.Where(x => hidden.Any(x.Contains)).Take(3).ToList();
        Assert.True(leaked.Count == 0, string.Join("\n", leaked));
        var saved = await app.Rig.ReadAsync(db => db.ApiLogs.ToListAsync());
        Assert.DoesNotContain(saved, x => hidden.Any(JsonSerializer.Serialize(x).Contains));
    }
}
