using Backend.Modules.GoogleDrive.Infrastructure;
using Backend.Modules.MediaFolder.Application;
using Backend.Modules.MediaAsset.Application;
using Backend.Modules.MediaCaption.Infrastructure;
using Backend.Modules.MediaCaption.Application;
using Backend.Data;
using Backend.Modules.GoogleDrive;
using Backend.Modules.MediaAsset;
using Backend.Modules.MediaCaption;
using Backend.Modules.MediaFolder;
using Backend.Shared.Repositories;
using Backend.Tests.Infrastructure;
using Backend.Tests.Modules.MediaAsset;
using Backend.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.Modules.MediaCaption;

/// <summary>R-024 B1: single generate-caption đang chạy → job được tạo → worker cũng gọi AI.
/// Caption người dùng ghi trước phải được giữ, item của worker thành Skipped.</summary>
public sealed class MediaCaptionRaceTests : IAsyncLifetime
{
    private const string UserCaption = "Nội dung của người dùng";
    private const string WorkerCaption = "Nội dung của worker";

    private readonly PostgresTestDatabase _database = PostgresTestDatabase.Create();
    private DbContextOptions<AppDbContext> _dbOptions = null!;

    public async Task InitializeAsync()
    {
        _dbOptions = _database.Options;
    }

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task WorkerDoesNotOverwriteCaptionWrittenBySingleGenerateWhenWaitIsSkippedAndBothAiCallsAreInFlight()
    {
        var (folderId, assetId) = await SeedAsync();
        var handler = new GatedChatHandler(
            CaptionAi.Json(UserCaption),
            CaptionAi.Json(WorkerCaption));

        await using var userDb = new AppDbContext(_dbOptions);
        var userService = CreateIntelligence(userDb, handler);
        var userTask = userService.GenerateCaptionAsync(assetId);
        await handler.Arrived(0).WaitAsync(TimeSpan.FromSeconds(10));

        await using (var jobDb = new AppDbContext(_dbOptions))
        {
            var jobs = new MediaCaptionJobService(new EfMediaCaptionJobStore(jobDb), new MediaFolderRepository(jobDb, new StubUserContext(), new EfDedicatedMediaFolderLookup(jobDb)));
            Assert.Equal(1, (await jobs.CreateAsync(folderId)).Total);
        }

        var services = new ServiceCollection()
            .AddScoped(_ => new AppDbContext(_dbOptions))
            .AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>())
            .AddMediaCaptionStore()
            .AddGoogleDriveAdapters()
            .AddScoped(sp => new MediaCaptionJobService(
                sp.GetRequiredService<IMediaCaptionJobStore>(),
                new MediaFolderRepository(sp.GetRequiredService<AppDbContext>(), new StubUserContext(),
                    sp.GetRequiredService<IDedicatedMediaFolderLookup>())))
            .AddScoped<IMediaAssetCaptionGenerator>(sp => CreateIntelligence(sp.GetRequiredService<AppDbContext>(), handler))
            .BuildServiceProvider();
        var worker = new RaceWorker(services.GetRequiredService<IServiceScopeFactory>(), TimeSpan.Zero);
        var workerTask = worker.RunOnceAsync();
        await worker.Ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        worker.Proceed.TrySetResult();
        await handler.Arrived(1).WaitAsync(TimeSpan.FromSeconds(10));

        handler.Release(0);
        await userTask.WaitAsync(TimeSpan.FromSeconds(10));
        handler.Release(1);
        await workerTask.WaitAsync(TimeSpan.FromSeconds(10));

        await using var db = new AppDbContext(_dbOptions);
        Assert.Equal(CaptionAi.Expected(UserCaption), (await db.MediaAssets.SingleAsync(x => x.Id == assetId)).Caption);
        var item = await db.MediaCaptionJobItems.SingleAsync();
        Assert.Equal(MediaCaptionJobItemStatus.Skipped, item.Status);
        var job = await db.MediaCaptionJobs.SingleAsync();
        Assert.Equal(0, job.Succeeded);
        Assert.Equal(1, job.Skipped);
        Assert.Equal(MediaCaptionJobStatus.Completed, job.Status);
        Assert.Equal(2, handler.RequestCount);
    }

    [Fact]
    public async Task WorkerStillWritesCaptionWhenNobodyElseDid()
    {
        var (folderId, assetId) = await SeedAsync();
        var handler = new GatedChatHandler(CaptionAi.Json(WorkerCaption));
        handler.Release(0);
        await using (var jobDb = new AppDbContext(_dbOptions))
            await new MediaCaptionJobService(new EfMediaCaptionJobStore(jobDb), new MediaFolderRepository(jobDb, new StubUserContext(), new EfDedicatedMediaFolderLookup(jobDb))).CreateAsync(folderId);
        var services = new ServiceCollection()
            .AddScoped(_ => new AppDbContext(_dbOptions))
            .AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>())
            .AddMediaCaptionStore()
            .AddGoogleDriveAdapters()
            .AddScoped(sp => new MediaCaptionJobService(
                sp.GetRequiredService<IMediaCaptionJobStore>(),
                new MediaFolderRepository(sp.GetRequiredService<AppDbContext>(), new StubUserContext(),
                    sp.GetRequiredService<IDedicatedMediaFolderLookup>())))
            .AddScoped<IMediaAssetCaptionGenerator>(sp => CreateIntelligence(sp.GetRequiredService<AppDbContext>(), handler))
            .BuildServiceProvider();

        var worker = new RaceWorker(services.GetRequiredService<IServiceScopeFactory>(), TimeSpan.Zero);
        var workerTask = worker.RunOnceAsync();
        await worker.Ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        worker.Proceed.TrySetResult();
        await workerTask;

        await using var db = new AppDbContext(_dbOptions);
        Assert.Equal(CaptionAi.Expected(WorkerCaption), (await db.MediaAssets.SingleAsync(x => x.Id == assetId)).Caption);
        Assert.Equal(MediaCaptionJobItemStatus.Succeeded, (await db.MediaCaptionJobItems.SingleAsync()).Status);
    }

    [Fact]
    public async Task WorkerWaitsForSingleGenerateAndDoesNotCallAiASecondTime()
    {
        var (folderId, assetId) = await SeedAsync();
        var handler = new GatedChatHandler(
            CaptionAi.Json(UserCaption),
            CaptionAi.Json(WorkerCaption));

        await using var userDb = new AppDbContext(_dbOptions);
        var userTask = CreateIntelligence(userDb, handler).GenerateCaptionAsync(assetId);
        await handler.Arrived(0).WaitAsync(TimeSpan.FromSeconds(10));
        await CreateJobAsync(folderId);

        var worker = new RaceWorker(CreateScopeFactory(handler), TimeSpan.FromSeconds(30));
        var workerTask = worker.RunOnceAsync();
        await worker.Ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        worker.Proceed.TrySetResult();

        handler.Release(0);
        await userTask.WaitAsync(TimeSpan.FromSeconds(10));
        await workerTask.WaitAsync(TimeSpan.FromSeconds(10));

        await using var db = new AppDbContext(_dbOptions);
        Assert.Equal(CaptionAi.Expected(UserCaption), (await db.MediaAssets.SingleAsync(x => x.Id == assetId)).Caption);
        Assert.Equal(MediaCaptionJobItemStatus.Skipped, (await db.MediaCaptionJobItems.SingleAsync()).Status);
        Assert.Equal(1, (await db.MediaCaptionJobs.SingleAsync()).Skipped);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task WorkerGeneratesWhenSingleGenerateFailedAndLeftNoCaption()
    {
        var (folderId, assetId) = await SeedAsync();
        var handler = new GatedChatHandler("{\"lines\":[]}", "{\"lines\":[]}", CaptionAi.Json(WorkerCaption));

        await using var userDb = new AppDbContext(_dbOptions);
        var userTask = CreateIntelligence(userDb, handler).GenerateCaptionAsync(assetId);
        await handler.Arrived(0).WaitAsync(TimeSpan.FromSeconds(10));
        await CreateJobAsync(folderId);
        var worker = new RaceWorker(CreateScopeFactory(handler), TimeSpan.FromSeconds(30));
        var workerTask = worker.RunOnceAsync();
        await worker.Ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        worker.Proceed.TrySetResult();

        handler.Release(0);
        await handler.Arrived(1).WaitAsync(TimeSpan.FromSeconds(10));
        handler.Release(1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => userTask.WaitAsync(TimeSpan.FromSeconds(10)));
        handler.Release(2);
        await workerTask.WaitAsync(TimeSpan.FromSeconds(10));

        await using var db = new AppDbContext(_dbOptions);
        Assert.Equal(CaptionAi.Expected(WorkerCaption), (await db.MediaAssets.SingleAsync(x => x.Id == assetId)).Caption);
        Assert.Equal(MediaCaptionJobItemStatus.Succeeded, (await db.MediaCaptionJobItems.SingleAsync()).Status);
    }

    [Fact]
    public async Task SingleGenerateIsRejectedAndAiNotCalledWhenAJobQueuedTheImageFirst()
    {
        var (folderId, assetId) = await SeedAsync();
        await CreateJobAsync(folderId);
        var handler = new GatedChatHandler(CaptionAi.Json(UserCaption));
        await using var userDb = new AppDbContext(_dbOptions);

        await Assert.ThrowsAsync<CaptionQueuedException>(() => CreateIntelligence(userDb, handler).GenerateCaptionAsync(assetId));

        Assert.Equal(0, handler.RequestCount);
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("\t")]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task WhitespaceOnlyCaptionIsTreatedAsEmptyEverywhere(string existing)
    {
        var (folderId, assetId) = await SeedAsync(existing);
        var handler = new GatedChatHandler(CaptionAi.Json(WorkerCaption));
        handler.Release(0);

        var job = await CreateJobAsync(folderId);
        Assert.Equal(1, job.Total);
        Assert.Equal(0, job.Skipped);
        var worker = new RaceWorker(CreateScopeFactory(handler), TimeSpan.Zero);
        var workerTask = worker.RunOnceAsync();
        await worker.Ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        worker.Proceed.TrySetResult();
        await workerTask;

        await using var db = new AppDbContext(_dbOptions);
        Assert.Equal(CaptionAi.Expected(WorkerCaption), (await db.MediaAssets.SingleAsync(x => x.Id == assetId)).Caption);
        Assert.Equal(MediaCaptionJobItemStatus.Succeeded, (await db.MediaCaptionJobItems.SingleAsync()).Status);
        Assert.Equal(1, (await db.MediaCaptionJobs.SingleAsync()).Succeeded);
    }

    [Fact]
    public async Task WorkerNeverOverwritesRealCaptionChangedFromWhitespaceWhileAiRuns()
    {
        var (folderId, assetId) = await SeedAsync("\t");
        var handler = new GatedChatHandler(CaptionAi.Json(WorkerCaption));
        await CreateJobAsync(folderId);
        var worker = new RaceWorker(CreateScopeFactory(handler), TimeSpan.Zero);
        var workerTask = worker.RunOnceAsync();
        await worker.Ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        worker.Proceed.TrySetResult();
        await handler.Arrived(0).WaitAsync(TimeSpan.FromSeconds(10));
        await using (var db = new AppDbContext(_dbOptions))
        {
            (await db.MediaAssets.SingleAsync(x => x.Id == assetId)).Caption = "tự viết";
            await db.SaveChangesAsync();
        }

        handler.Release(0);
        await workerTask.WaitAsync(TimeSpan.FromSeconds(10));

        await using var verify = new AppDbContext(_dbOptions);
        Assert.Equal("tự viết", (await verify.MediaAssets.SingleAsync(x => x.Id == assetId)).Caption);
        Assert.Equal(MediaCaptionJobItemStatus.Skipped, (await verify.MediaCaptionJobItems.SingleAsync()).Status);
    }

    [Fact]
    public void DefaultInFlightWaitOutlastsTheSingleGenerateDeadline()
    {
        var wait = new RaceWorker(CreateScopeFactory(new GatedChatHandler()), null).DefaultWait;

        Assert.True(wait >= MediaIntelligenceService.CaptionMaxDuration,
            $"InFlightWait {wait} < single generate deadline {MediaIntelligenceService.CaptionMaxDuration}");
        Assert.True(
            wait >= MediaIntelligenceService.CaptionAiRequestTimeout * MediaIntelligenceService.CaptionMaxAttempts,
            $"InFlightWait {wait} < {MediaIntelligenceService.CaptionMaxAttempts} x {MediaIntelligenceService.CaptionAiRequestTimeout}");
    }


    [Fact]
    [Trait("Category", "Slow")]
    public async Task SlowStorageHitsSingleGenerateDeadline_ReleasesMarker_AndWorkerCallsAiOnce()
    {
        // Deadline thu nhỏ: 2 x 100ms + 100ms = 300ms. Storage treo 5s và bỏ qua token.
        var timeouts = new MediaAiTimeouts(
            CaptionRequest: TimeSpan.FromMilliseconds(100),
            AnalysisRequest: MediaAiTimeouts.Default.AnalysisRequest,
            CaptionPreparationAllowance: TimeSpan.FromMilliseconds(1500));
        var (folderId, assetId) = await SeedAsync();
        var handler = new GatedChatHandler(CaptionAi.Json(WorkerCaption));
        handler.Release(0);
        var slowStorage = new FirstExistsHangsStorage();

        await using var userDb = new AppDbContext(_dbOptions);
        var user = new MediaIntelligenceService(new HttpClient(handler), userDb, slowStorage,
            CaptionAiOptions.Create(), NullLogger<MediaIntelligenceService>.Instance, new CaptionQueueAdapter(userDb), new DriveCaptionPolicyAdapter()) { Timeouts = timeouts };
        var started = System.Diagnostics.Stopwatch.StartNew();
        var userTask = user.GenerateCaptionAsync(assetId);
        await slowStorage.Hanging.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await CreateJobAsync(folderId);
        var worker = new RaceWorker(CreateScopeFactory(handler), TimeSpan.FromSeconds(30));
        var workerTask = worker.RunOnceAsync();
        await worker.Ready.Task.WaitAsync(TimeSpan.FromSeconds(10));

        worker.Proceed.TrySetResult();

        var ex = await Assert.ThrowsAsync<TimeoutException>(() => userTask.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains("caption không đổi", ex.Message);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(2), $"single generate ran {started.Elapsed}");
        await workerTask.WaitAsync(TimeSpan.FromSeconds(5));

        await using var db = new AppDbContext(_dbOptions);
        Assert.Equal(CaptionAi.Expected(WorkerCaption), (await db.MediaAssets.SingleAsync(x => x.Id == assetId)).Caption);
        Assert.Equal(MediaCaptionJobItemStatus.Succeeded, (await db.MediaCaptionJobItems.SingleAsync()).Status);
        Assert.Equal(1, handler.RequestCount);
    }

    private async Task<MediaCaptionJobModel> CreateJobAsync(Guid folderId)
    {
        await using var jobDb = new AppDbContext(_dbOptions);
        return await new MediaCaptionJobService(new EfMediaCaptionJobStore(jobDb), new MediaFolderRepository(jobDb, new StubUserContext(), new EfDedicatedMediaFolderLookup(jobDb))).CreateAsync(folderId);
    }

    private IServiceScopeFactory CreateScopeFactory(HttpMessageHandler handler) => new ServiceCollection()
        .AddScoped(_ => new AppDbContext(_dbOptions))
        .AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>())
        .AddMediaCaptionStore()
        .AddGoogleDriveAdapters()
        .AddScoped(sp => new MediaCaptionJobService(
            sp.GetRequiredService<IMediaCaptionJobStore>(),
            new MediaFolderRepository(sp.GetRequiredService<AppDbContext>(), new StubUserContext(),
                sp.GetRequiredService<IDedicatedMediaFolderLookup>())))
        .AddScoped<IMediaAssetCaptionGenerator>(sp => CreateIntelligence(sp.GetRequiredService<AppDbContext>(), handler))
        .BuildServiceProvider()
        .GetRequiredService<IServiceScopeFactory>();

    private static MediaIntelligenceService CreateIntelligence(AppDbContext db, HttpMessageHandler handler) => new(
        new HttpClient(handler), db, new InMemoryImageStorage(), CaptionAiOptions.Create(),
        NullLogger<MediaIntelligenceService>.Instance, new CaptionQueueAdapter(db), new DriveCaptionPolicyAdapter());

    private async Task<(Guid FolderId, Guid AssetId)> SeedAsync(string? caption = null)
    {
        await using var db = new AppDbContext(_dbOptions);
        var root = new MediaFolderModel { Id = Guid.NewGuid(), Name = "Google Drive" };
        var folder = new MediaFolderModel { Id = Guid.NewGuid(), Name = "Child", ParentFolderId = root.Id };
        var asset = new MediaAssetModel
        {
            Id = Guid.NewGuid(), FolderId = folder.Id, FileName = "a.png", StoragePath = "a.png",
            MimeType = "image/png", Caption = caption, CreatedAt = DateTime.UtcNow
        };
        db.AddRange(root, folder, asset);
        (await db.GoogleDriveSyncStates.SingleAsync(x => x.Id == GoogleDriveSyncStateModel.SingletonId))
            .DedicatedFolderId = root.Id;
        await db.SaveChangesAsync();
        return (folder.Id, asset.Id);
    }

    private sealed class RaceWorker(IServiceScopeFactory scopeFactory, TimeSpan? inFlightWait)
        : MediaCaptionWorker(scopeFactory, Options.Create(new MediaCaptionWorkerOptions()), NullLogger<MediaCaptionWorker>.Instance)
    {
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Proceed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override TimeSpan InFlightWait => inFlightWait ?? base.InFlightWait;
        public TimeSpan DefaultWait => base.InFlightWait;
        public Task RunOnceAsync() => ProcessOneAsync(CancellationToken.None);

        protected override async Task ProcessItemAsync(Guid itemId, CancellationToken ct)
        {
            Ready.TrySetResult();
            await Proceed.Task;
            await base.ProcessItemAsync(itemId, ct);
        }
    }

    /// <summary>ExistsAsync lần đầu treo cho đến khi bị huỷ; các lần sau trả ngay.</summary>
    private sealed class FirstExistsHangsStorage : Backend.Shared.Storage.IFileStorageService
    {
        private readonly InMemoryImageStorage _inner = new();
        public TaskCompletionSource Hanging { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;

        public async Task<bool> ExistsAsync(string storageKey, CancellationToken ct = default)
        {
            if (Interlocked.Increment(ref _calls) != 1) return true;
            Hanging.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { }
            ct.ThrowIfCancellationRequested();
            return true;
        }

        public Task<Stream> OpenReadAsync(string storageKey, CancellationToken ct = default) => _inner.OpenReadAsync(storageKey, ct);
        public Task<Backend.Shared.Storage.FileSaveResult> SaveAsync(
            Stream? source, string fileName, string? contentType, long length, string folder, CancellationToken ct = default)
            => _inner.SaveAsync(source, fileName, contentType, length, folder, ct);
        public Task<Backend.Shared.Storage.FileSaveResult> SaveBytesAsync(byte[] data, string folder, string extension, string contentType, CancellationToken ct = default) => _inner.SaveBytesAsync(data, folder, extension, contentType, ct);
        public Task DeleteAsync(string storageKey, CancellationToken ct = default) => _inner.DeleteAsync(storageKey, ct);
    }

    private sealed class StubUserContext : IUserContext
    {
        public Guid? GetCurrentUserId() => null;
        public string? GetCurrentUserName() => "test";
        public IReadOnlyList<string> GetCurrentUserRoles() => ["Admin"];
    }
}
