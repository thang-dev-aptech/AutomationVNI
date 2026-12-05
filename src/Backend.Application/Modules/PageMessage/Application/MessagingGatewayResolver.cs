using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Enums;

namespace Backend.Modules.PageMessage.Application;

public sealed class MessagingGatewayResolver
{
    private readonly Dictionary<(SocialPlatform Platform, MessagingMode Mode), IMessagingGateway> _gateways = new();
    private readonly IMessagingModePolicy _policy;

    public MessagingGatewayResolver(
        IEnumerable<IMessagingGateway> gateways,
        IMessagingModePolicy policy)
    {
        foreach (var gateway in gateways)
        {
            var key = (gateway.Platform, gateway.Mode);
            if (!_gateways.TryAdd(key, gateway))
            {
                throw new InvalidOperationException(
                    $"Nhiều gateway cùng ({gateway.Platform}, {gateway.Mode}).");
            }
        }

        _policy = policy;
    }

    public IMessagingGateway Resolve(SocialChannelModel channel)
    {
        var mode = _policy.ModeFor(channel);
        if (_gateways.TryGetValue((channel.Platform, mode), out var gateway))
            return gateway;

        throw new InvalidOperationException(
            $"Không có gateway cho kênh {channel.Id}, platform {channel.Platform}, mode {mode}.");
    }
}
