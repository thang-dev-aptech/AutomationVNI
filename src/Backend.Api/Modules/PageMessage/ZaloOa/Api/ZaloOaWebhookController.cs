using System.Buffers;
using Backend.Modules.PageMessage.ZaloOa.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Backend.Modules.PageMessage.ZaloOa.Api;

[ApiController]
[Route("api/zalo-oa")]
[AllowAnonymous]
public sealed class ZaloOaWebhookController(IZaloOaWebhookReceiver receiver,
    ILogger<ZaloOaWebhookController> logger,
    IOptions<ZaloOaOptions> options) : ControllerBase
{
    private const int MaxBodyBytes = 256 * 1024;

    [HttpPost("webhook")]
    [RequestSizeLimit(MaxBodyBytes)]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        if (!options.Value.Enabled) return NotFound();
        if (!receiver.IsAvailable) return StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (Request.ContentLength is > MaxBodyBytes) return StatusCode(StatusCodes.Status413PayloadTooLarge);

        var rented = ArrayPool<byte>.Shared.Rent(MaxBodyBytes + 1);
        try
        {
            var length = 0;
            while (length <= MaxBodyBytes)
            {
                var read = await Request.Body.ReadAsync(rented.AsMemory(length,
                    Math.Min(8192, MaxBodyBytes + 1 - length)), ct);
                if (read == 0) break;
                length += read;
                if (length > MaxBodyBytes) return StatusCode(StatusCodes.Status413PayloadTooLarge);
            }

            try
            {
                var result = await receiver.ReceiveAsync(rented.AsMemory(0, length),
                    Request.Headers["X-ZEvent-Signature"].FirstOrDefault(), ct);
                return result switch
                {
                    ZaloOaWebhookReceiveResult.Accepted or ZaloOaWebhookReceiveResult.Duplicate => Ok(),
                    ZaloOaWebhookReceiveResult.InvalidSignature => Unauthorized(),
                    ZaloOaWebhookReceiveResult.InvalidPayload => BadRequest(),
                    _ => StatusCode(StatusCodes.Status503ServiceUnavailable)
                };
            }
            catch (Exception ex)
            {
                logger.LogError("Zalo webhook could not be persisted ({FailureType})", ex.GetType().Name);
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }
        catch (BadHttpRequestException ex)
        {
            return StatusCode(ex.StatusCode);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented, clearArray: true);
        }
    }
}
