using System.Security.Cryptography;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.PlanEditor.Confirmation;
using BuildMind.Application.Features.Survey.Abstractions;
using BuildMind.Application.Features.Survey.Contracts;
using BuildMind.Application.Features.Survey.Services;
using BuildMind.Domain.Entities;
using SurveyEntity = BuildMind.Domain.Entities.Survey;
using Xunit;

namespace BuildMind.Application.UnitTests.Survey;

public sealed class SurveyUploadServiceTests
{
    private static readonly Guid UserId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static readonly Guid ProjectId =
        Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly Guid StorageId =
        Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static readonly DateTimeOffset UploadedAt =
        new(2026, 11, 27, 9, 0, 0, TimeSpan.Zero);

    private static readonly byte[] PdfBytes =
        System.Text.Encoding.ASCII.GetBytes("%PDF-1.7\nSurvey test content");

    [Fact]
    public async Task UploadAsync_ValidPdfStoresAndPersistsQueuedSurvey()
    {
        var storage = new StorageDouble();
        var repository = new SurveyRepositoryDouble();
        var service = CreateService(storage, repository);

        var request = new UploadSurveyRequest(
            ProjectId,
            "site-plan.pdf",
            " APPLICATION/PDF ",
            PdfBytes.Length,
            new MemoryStream(PdfBytes));

        var result = await service.UploadAsync(
            request,
            CancellationToken.None);

        Assert.NotEqual(Guid.Empty, result.SurveyId);
        Assert.Equal("Queued", result.Status);
        Assert.Equal(UploadedAt, result.UploadedAtUtc);

        Assert.Equal(1, storage.StoreCalls);
        Assert.Equal(0, storage.DeleteCalls);
        Assert.Equal(PdfBytes, storage.StoredBytes);

        Assert.NotNull(repository.AddedSurvey);
        Assert.Equal(result.SurveyId, repository.AddedSurvey.Id);
        Assert.Equal(ProjectId, repository.AddedSurvey.ProjectId);
        Assert.Equal(UserId, repository.AddedSurvey.UploadedBy);
        Assert.Equal(StorageId, repository.AddedSurvey.StorageId);
        Assert.Equal("site-plan.pdf", repository.AddedSurvey.OriginalFileName);
        Assert.Equal("application/pdf", repository.AddedSurvey.MediaType);
        Assert.Equal((long)PdfBytes.Length, repository.AddedSurvey.ByteLength);
        Assert.Equal(
            Convert.ToHexString(SHA256.HashData(PdfBytes)).ToLowerInvariant(),
            repository.AddedSurvey.Sha256Hash);
        Assert.Equal(SurveyStatus.Queued, repository.AddedSurvey.Status);
    }

    [Fact]
    public async Task UploadAsync_UnauthenticatedUserIsRejected()
    {
        var storage = new StorageDouble();
        var repository = new SurveyRepositoryDouble();
        var service = CreateService(
            storage,
            repository,
            authenticated: false);

        var request = CreateRequest();

        await Assert.ThrowsAsync<UnauthenticatedAccessException>(
            () => service.UploadAsync(request, CancellationToken.None));

        Assert.Equal(0, storage.StoreCalls);
        Assert.Null(repository.AddedSurvey);
    }

    [Fact]
    public async Task UploadAsync_NonOwnerCannotUpload()
    {
        var storage = new StorageDouble();
        var repository = new SurveyRepositoryDouble();
        var service = CreateService(
            storage,
            repository,
            ownsProject: false);

        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => service.UploadAsync(CreateRequest(), CancellationToken.None));

        Assert.Equal(0, storage.StoreCalls);
        Assert.Null(repository.AddedSurvey);
    }

    [Fact]
    public async Task UploadAsync_DeclaredLengthMismatchIsRejected()
    {
        var storage = new StorageDouble();
        var repository = new SurveyRepositoryDouble();
        var service = CreateService(storage, repository);

        var request = new UploadSurveyRequest(
            ProjectId,
            "site-plan.pdf",
            "application/pdf",
            PdfBytes.Length + 1,
            new MemoryStream(PdfBytes));

        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => service.UploadAsync(request, CancellationToken.None));

        Assert.Equal("FILE_SIZE_MISMATCH", exception.Message);
        Assert.Equal(0, storage.StoreCalls);
        Assert.Null(repository.AddedSurvey);
    }

    [Fact]
    public async Task UploadAsync_PersistenceConflictDeletesStoredFile()
    {
        var storage = new StorageDouble();
        var repository = new SurveyRepositoryDouble
        {
            ReturnNullOnAdd = true
        };

        var service = CreateService(storage, repository);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.UploadAsync(CreateRequest(), CancellationToken.None));

        Assert.Equal("SURVEY_PERSISTENCE_CONFLICT", exception.Message);
        Assert.Equal(1, storage.StoreCalls);
        Assert.Equal(1, storage.DeleteCalls);
        Assert.Equal(StorageId, storage.DeletedStorageId);
    }

    private static UploadSurveyRequest CreateRequest() =>
        new(
            ProjectId,
            "site-plan.pdf",
            "application/pdf",
            PdfBytes.Length,
            new MemoryStream(PdfBytes));

    private static SurveyUploadService CreateService(
        StorageDouble storage,
        SurveyRepositoryDouble repository,
        bool ownsProject = true,
        bool authenticated = true) =>
        new(
            new CurrentUserDouble(authenticated ? UserId : null),
            new OwnershipGateDouble(ownsProject),
            storage,
            repository,
            new SurveyUploadValidator(),
            new FixedTimeProvider(UploadedAt));

    private sealed class CurrentUserDouble(Guid? userId) : ICurrentUser
    {
        public bool IsAuthenticated => userId.HasValue;
        public Guid? UserId => userId;
        public IReadOnlySet<string> Roles { get; } = new HashSet<string>();

        public Guid GetRequiredUserId() =>
            userId ?? throw new UnauthenticatedAccessException();
    }

    private sealed class OwnershipGateDouble(bool ownsProject)
        : IProjectOwnershipGate
    {
        public Task<bool> OwnsProjectAsync(
            Guid projectId,
            Guid authenticatedUserId,
            CancellationToken cancellationToken) =>
            Task.FromResult(
                ownsProject &&
                projectId == ProjectId &&
                authenticatedUserId == UserId);
    }

    private sealed class StorageDouble : ISurveyStorage
    {
        public int StoreCalls { get; private set; }
        public int DeleteCalls { get; private set; }
        public Guid? DeletedStorageId { get; private set; }
        public byte[]? StoredBytes { get; private set; }

        public async Task<Guid> StoreAsync(
            Stream content,
            string mediaType,
            CancellationToken cancellationToken)
        {
            StoreCalls++;
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy, cancellationToken);
            StoredBytes = copy.ToArray();
            return StorageId;
        }

        public Task DeleteAsync(
            Guid storageId,
            CancellationToken cancellationToken)
        {
            DeleteCalls++;
            DeletedStorageId = storageId;
            return Task.CompletedTask;
        }
    }

    private sealed class SurveyRepositoryDouble : ISurveyRepository
    {
        public SurveyEntity? AddedSurvey { get; private set; }
        public bool ReturnNullOnAdd { get; init; }

        public Task<SurveyEntity?> GetAsync(
            Guid projectId,
            Guid surveyId,
            CancellationToken cancellationToken) =>
            Task.FromResult<SurveyEntity?>(null);

        public Task<SurveyEntity?> AddAsync(
            SurveyEntity survey,
            CancellationToken cancellationToken)
        {
            AddedSurvey = survey;
            return Task.FromResult(ReturnNullOnAdd ? null : survey);
        }

        public Task<bool> UpdateAsync(
            SurveyEntity survey,
            long expectedStateVersion,
            CancellationToken cancellationToken) =>
            Task.FromResult(false);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now)
        : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
