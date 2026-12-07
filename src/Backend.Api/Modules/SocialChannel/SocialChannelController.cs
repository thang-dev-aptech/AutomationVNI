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
        if (string.IsNullOrWhiteSpace(request.PageName)) throw new ArgumentException("Tên page không được để trống");
        if (string.IsNullOrWhiteSpace(request.AccessToken)) throw new ArgumentException("Access token không được để trống");
        return await _repo.CreateAsync(request, ct);
    }

    protected override Task<SocialChannelModel?> UpdateEntityAsync(Guid id, UpdateSocialChannelRequest request, CancellationToken ct)
        => _repo.UpdateAsync(id, request, ct);

    protected override Task<PagedResult<SocialChannelResponse>> FilterEntitiesAsync(SocialChannelFilterRequest request, CancellationToken ct)
        => _repo.FilterAsync(request, ct);

    // Ba action ghi chỉ dành cho Admin, khớp canManageChannels ở ClientApp. Quyền đặt trên action thật
    // (không phải helper protected); verb và template kế thừa từ BaseController.
    [Authorize(Roles = "Admin")]
    public override Task<IActionResult> Create([FromBody] CreateSocialChannelRequest request, CancellationToken ct)
        => base.Create(request, ct);

    [Authorize(Roles = "Admin")]
    public override Task<IActionResult> Update(Guid id, [FromBody] UpdateSocialChannelRequest request, CancellationToken ct)
        => base.Update(id, request, ct);

    [Authorize(Roles = "Admin")]
    public override Task<IActionResult> SoftDelete(Guid id, CancellationToken ct)
        => base.SoftDelete(id, ct);
}
