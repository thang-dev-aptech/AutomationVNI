using System.Collections.Concurrent;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>Đánh thức lần hỏi chờ khi hàng chờ của tài khoản đổi. Chỉ trong bộ nhớ của một tiến trình.</summary>
public sealed class ZaloPersonalSendSignal
{
    private sealed class Slot
    {
        public long Version;
        public TaskCompletionSource Next = New();
        public static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly ConcurrentDictionary<Guid, Slot> slots = new();

    public long Version(Guid channelId)
    {
        var slot = Get(channelId);
        lock (slot) return slot.Version;
    }

    public void Raise(Guid channelId)
    {
        var slot = Get(channelId);
        TaskCompletionSource waiting;
        lock (slot)
        {
            slot.Version++;
            waiting = slot.Next;
            slot.Next = Slot.New();
        }
        waiting.TrySetResult();
    }

    /// <summary>Trả về khi phiên bản khác <paramref name="since"/> hoặc hết <paramref name="max"/>.</summary>
    public async Task WaitAsync(Guid channelId, long since, TimeSpan max, CancellationToken ct)
    {
        var slot = Get(channelId);
        Task next;
        lock (slot)
        {
            if (slot.Version != since || max <= TimeSpan.Zero) return;
            next = slot.Next.Task;
        }
        try { await next.WaitAsync(max, ct); }
        catch (TimeoutException) { }
    }

    private Slot Get(Guid channelId) => slots.GetOrAdd(channelId, _ => new Slot());
}
