namespace Backend.Modules.MediaAsset.Application;

/// <summary>Caption bị khoá vì ảnh đang có item Pending/Running trong caption job (MEDIA_CAPTION_QUEUED).</summary>
public class CaptionQueuedException()
    : InvalidOperationException("Ảnh đang trong hàng chờ sinh caption");
