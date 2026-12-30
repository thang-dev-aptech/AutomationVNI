using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;
using Xunit;

namespace Backend.Tests.ZaloPersonal;

public sealed class ZaloCampaignApiTests
{
    private const string Base = "/api/zalo-personal/campaigns";
    private const string SecretTemplate = "Mẫu kín chào {ten_khach}";
    private const string SecretName = "Tên khách kín";

    private static byte[] RealJpeg()
    {
        using var bitmap = new SKBitmap(8, 6);
        bitmap.Erase(SKColors.White);
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 80);
        return data.ToArray();
    }

    private static async Task<(int Status, JsonElement Body)> FormAsync(SendApp app, string token, object form, byte[]? image = null,
        HttpMethod? method = null, string path = Base)
    {
        using var content = new MultipartFormDataContent { { new StringContent(JsonSerializer.Serialize(form), Encoding.UTF8), "data" } };
        if (image is not null) content.Add(new ByteArrayContent(image), "image", "anh.jpg");
        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, path) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await app.Client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return ((int)response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private static object Form(SendApp app, Guid group, string template = SecretTemplate) => new
    {
        requestId = Guid.NewGuid(), channelId = app.Rig.Channel, name = "Khai giảng", template, fallbackName = "bạn",
        groupIds = new[] { group }, directIds = Array.Empty<Guid>(), tagIds = Array.Empty<Guid>(), startAt = (string?)null,
        fromMinute = 480, toMinute = 1260, stopAfter = (string?)null, keepImage = false, version = (int?)null,
    };

    private static async Task<Guid> GroupAsync(SendApp app)
    {
        var group = await app.Rig.ConversationAsync("7001", group: true);
        await app.Rig.WriteAsync(async db =>
            (await db.PageConversations.SingleAsync(x => x.Id == group)).ParticipantName = SecretName);
        return group;
    }

    private static async Task<Guid> CreateAsync(SendApp app, byte[]? image = null)
    {
        var (status, body) = await FormAsync(app, app.Minh, Form(app, await GroupAsync(app)), image);
        Assert.Equal(200, status);
        return body.GetProperty("data").GetGuid();
    }

    private static (HttpMethod Method, string Path, object? Body)[] Reads(Guid id) =>
    [
        (HttpMethod.Get, $"{Base}/setup", null), (HttpMethod.Get, Base, null), (HttpMethod.Get, $"{Base}/{id}", null),
        (HttpMethod.Post, $"{Base}/{id}/items/search", new { filter = (string?)null, q = "", page = 1 }),
        (HttpMethod.Get, $"{Base}/{id}/image", null),
    ];

    private static (HttpMethod Method, string Path, object? Body)[] Changes(Guid id, Guid channel) =>
    [
        (HttpMethod.Post, $"{Base}/recipients/search", new { channelId = channel, groups = true, q = "" }),
        (HttpMethod.Get, $"{Base}/recipients/tags?channelId={channel}", null),
        (HttpMethod.Post, $"{Base}/{id}/start", new { version = 1, skipItemIds = Array.Empty<Guid>() }),
        (HttpMethod.Post, $"{Base}/{id}/pause", null), (HttpMethod.Post, $"{Base}/{id}/resume", new { version = 1 }),
        (HttpMethod.Post, $"{Base}/{id}/cancel", null), (HttpMethod.Post, $"{Base}/{id}/retry", new { version = 1 }),
        (HttpMethod.Post, $"{Base}/{id}/items/{Guid.NewGuid()}/skip", null),
    ];

    [Fact]
    public async Task ReviewerCanReadButNotChange()
    {
        await using var app = await SendApp.StartAsync();
        var id = await CreateAsync(app, RealJpeg());

        foreach (var (method, path, body) in Changes(id, app.Rig.Channel))
            Assert.Equal(403, (await app.CallAsync(method, path, app.Ha, body)).Status);
        Assert.Equal(403, (await FormAsync(app, app.Ha, Form(app, Guid.NewGuid()))).Status);
        Assert.Equal(403, (await FormAsync(app, app.Ha, Form(app, Guid.NewGuid()), method: HttpMethod.Put, path: $"{Base}/{id}")).Status);
        foreach (var (method, path, body) in Reads(id))
        {
            using var response = await app.SendAsync(method, path, app.Ha, body);
            Assert.Equal(200, (int)response.StatusCode);
        }
    }

    [Fact]
    public async Task OutsiderGetsNothing()
    {
        await using var app = await SendApp.StartAsync();
        var id = await CreateAsync(app);

        foreach (var (method, path, body) in Reads(id).Concat(Changes(id, app.Rig.Channel)))
            Assert.Equal(403, (await app.CallAsync(method, path, app.Outsider, body)).Status);
        Assert.Equal(403, (await FormAsync(app, app.Outsider, Form(app, Guid.NewGuid()))).Status);
    }

    [Fact]
    public async Task FullRunThroughHttp()
    {
        await using var app = await SendApp.StartAsync();
        await app.Rig.GrantAsync(app.Rig.Minh);
        await app.Rig.VersionAsync("1.18.0");
        var image = RealJpeg();
        var id = await CreateAsync(app, image);
        var (_, items) = await app.CallAsync(HttpMethod.Post, $"{Base}/{id}/items/search", app.Minh,
            new { filter = "Waiting", q = "", page = 1 });
        Assert.Equal(1, items.GetProperty("data").GetProperty("total").GetInt32());
        using (var picture = await app.SendAsync(HttpMethod.Get, $"{Base}/{id}/image", app.Minh))
        {
            Assert.Equal(image, await picture.Content.ReadAsByteArrayAsync());
            Assert.Equal("nosniff", Assert.Single(picture.Headers.GetValues("X-Content-Type-Options")));
            Assert.True(picture.Headers.CacheControl!.NoStore);
        }

        Assert.Equal(200, (await app.CallAsync(HttpMethod.Post, $"{Base}/{id}/start", app.Minh,
            new { version = 1, skipItemIds = Array.Empty<Guid>() })).Status);
        await app.Rig.ReadyAsync();
        await app.Rig.Store().SettleAsync(app.Rig.Channel, default);
        var nonce = Guid.NewGuid();
        Assert.Equal(200, (await app.ClaimAsync(nonce)).Status);
        Assert.Equal(200, (await app.ReportAsync(nonce, "sent", "7101")).Status);

        var (_, detail) = await app.CallAsync(HttpMethod.Get, $"{Base}/{id}", app.Minh);
        Assert.Equal(1, detail.GetProperty("data").GetProperty("counts").GetProperty("Sent").GetInt32());
        Assert.Equal("Done", detail.GetProperty("data").GetProperty("status").GetString());
    }

    [Fact]
    public async Task RefusalCarriesReasonAndDetails()
    {
        await using var app = await SendApp.StartAsync();

        var (status, body) = await FormAsync(app, app.Minh, Form(app, await GroupAsync(app), "Chào {ten_khachh}"));

        Assert.Equal(409, status);
        Assert.Equal("ZALO_CAMPAIGN_REFUSED", body.GetProperty("errorCode").GetString());
        var data = body.GetProperty("data");
        Assert.Equal("sai-bien", data.GetProperty("reason").GetString());
        Assert.Equal("{ten_khachh}", Assert.Single(data.GetProperty("details").EnumerateArray()).GetString());
        Assert.Equal(404, (await app.CallAsync(HttpMethod.Get, $"{Base}/{Guid.NewGuid()}", app.Minh)).Status);
    }

    [Fact]
    public async Task DisabledZaloPersonalIs404()
    {
        await using var app = await SendApp.StartAsync(enabled: false);

        Assert.Equal(404, (await app.CallAsync(HttpMethod.Get, Base, app.Minh)).Status);
        Assert.Equal(404, (await app.CallAsync(HttpMethod.Get, $"{Base}/setup", app.Admin)).Status);
    }

    [Fact]
    public async Task LogsHaveNoContent()
    {
        await using var app = await SendApp.StartAsync();
        var id = await CreateAsync(app);
        await app.CallAsync(HttpMethod.Post, $"{Base}/{id}/items/search", app.Minh, new { filter = (string?)null, q = SecretName, page = 1 });
        await app.CallAsync(HttpMethod.Get, $"{Base}/{id}", app.Minh);
        await app.CallAsync(HttpMethod.Post, $"{Base}/{id}/start", app.Minh, new { version = 1, skipItemIds = Array.Empty<Guid>() });

        Assert.NotEmpty(app.Logs);
        Assert.DoesNotContain(app.Logs, x => x.Contains("Mẫu kín") || x.Contains(SecretName));
    }
}
