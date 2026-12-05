namespace Backend.Modules.SocialComment;

public interface ISocialCommentThreadReader
{
    Task<SocialCommentResponse?> GetThreadAsync(Guid id, CancellationToken ct = default);
}
