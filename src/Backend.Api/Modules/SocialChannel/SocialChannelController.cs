using Backend.Modules.SocialChannel.Application;
using Backend.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ChannelRepository = Backend.Modules.SocialChannel.Application.SocialChannelRepository;

namespace Backend.Modules.SocialChannel;

[ApiController]
[Route("api/[controller]")]
public class SocialChannelController
    : BaseController<SocialChannelModel, ChannelRepository,
        CreateSocialChannelRequest, UpdateSocialChannelRequest,
        SocialChannelFilterRequest, SocialChannelResponse>
{
    private readonly ChannelRepository _repo;

    public SocialChannelController(ChannelRepository repository) : base(repository)
        => _repo = repository;

    protected override string EntityLabel => "kênh mạng xã hội";
    protected override SocialChannelResponse ToResponse(SocialChannelModel e) => ChannelRepository.ToResponse(e);

    protected override async Task<SocialChannelModel> CreateEntityAsync(CreateSocialChannelRequest request, CancellationToken ct)
    {
        if (request.ChannelType == Backend.Modules.SocialChannel.Enums.SocialChannelType.ZaloPersonal)
            throw new UnauthorizedAccessException("Personal Zalo channels must be paired through Zalo Personal.");
        if (request.Platform == Backend.Modules.SocialChannel.Enums.SocialPlatform.Zalo)
            throw new UnauthorizedAccessException("Zalo OA channels must be created through OAuth.");
        if (string.IsNullOrWhiteSpace(request.PageName)) throw new ArgumentException("Tên page không được để trống");
        if (string.IsNullOrWhiteSpace(request.AccessToken)) throw new ArgumentException("Access token không được để trống");
        return await _repo.CreateAsync(request, ct);
    }

    protected override async Task<SocialChannelModel?> UpdateEntityAsync(Guid id, UpdateSocialChannelRequest request, CancellationToken ct)
    {
        var current = await _repo.GetByIdAsync(id, ct);
        if (current?.Platform == Backend.Modules.SocialChannel.Enums.SocialPlatform.Zalo)
            throw new UnauthorizedAccessException("Zalo OA channels must be managed through OAuth.");
        return await _repo.UpdateAsync(id, request, ct);
    }

    protected override Task<PagedResult<SocialChannelResponse>> FilterEntitiesAsync(SocialChannelFilterRequest request, CancellationToken ct)
        => _repo.FilterAsync(request, ct);

    // Ba action ghi chỉ dành cho Admin, khớp canManageChannels ở ClientApp. Quyền đặt trên action thật
    // (không phải helper protected); verb và template kế thừa từ BaseController.
    [Authorize(Roles = "Admin")]
    public override Task<IActionResult> Create([FromBody] CreateSocialChannelRequest request, CancellationToken ct)
        => request.Platform == Backend.Modules.SocialChannel.Enums.SocialPlatform.Zalo
            || request.ChannelType == Backend.Modules.SocialChannel.Enums.SocialChannelType.ZaloPersonal
            ? Task.FromResult<IActionResult>(Forbid()) : base.Create(request, ct);

    [Authorize(Roles = "Admin")]
    public override async Task<IActionResult> Update(Guid id, [FromBody] UpdateSocialChannelRequest request, CancellationToken ct)
    {
        if ((await _repo.GetByIdAsync(id, ct))?.Platform == Backend.Modules.SocialChannel.Enums.SocialPlatform.Zalo)
            return Forbid();
        return await base.Update(id, request, ct);
    }

    [Authorize(Roles = "Admin")]
    public override Task<IActionResult> SoftDelete(Guid id, CancellationToken ct)
        => GuardedSoftDelete(id, ct);

    private async Task<IActionResult> GuardedSoftDelete(Guid id, CancellationToken ct)
    {
        var current = await _repo.GetByIdAsync(id, ct);
        if (current?.Platform == Backend.Modules.SocialChannel.Enums.SocialPlatform.Zalo) return Forbid();
        return await base.SoftDelete(id, ct);
    }
}
