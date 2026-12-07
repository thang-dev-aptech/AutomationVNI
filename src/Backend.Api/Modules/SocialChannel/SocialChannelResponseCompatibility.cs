using Backend.Modules.SocialChannel.Application;

namespace Backend.Modules.SocialChannel;

// Keeps the qualified MediaFolder mapper call compiling until t6 moves the Page pickers.
internal static class SocialChannelRepository
{
    internal static SocialChannelResponse ToResponse(SocialChannelModel channel)
        => Application.SocialChannelRepository.ToResponse(channel);
}
