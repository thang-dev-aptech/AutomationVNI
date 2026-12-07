namespace Backend.Modules.MediaAsset.Application;

public interface IImageOverlayService
{
    Task<ImageOverlayResult> RenderAsync(ImageOverlayRequest request, CancellationToken ct = default);
}
