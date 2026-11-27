using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.PlanEditor.Confirmation;
using BuildMind.Application.Features.Survey.Abstractions;
using BuildMind.Application.Features.Survey.Services;
using BuildMind.Domain.Entities;
using SurveyEntity = BuildMind.Domain.Entities.Survey;
using Xunit;

namespace BuildMind.Application.UnitTests.Survey;

public sealed class SurveyStatusServiceTests
{
    private static readonly Guid UserId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static readonly Guid ProjectId =
        Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly Guid SurveyId =
        Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static readonly DateTimeOffset UploadedAt =
        new(2026, 11, 27, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetAsync_OwnerReceivesSurveyStatus()
    {
        var survey = CreateSurvey();
        var repository = new SurveyRepositoryDouble(survey);
        var service = CreateService(repository);

        var result = await service.GetAsync(
            ProjectId,
            SurveyId,
            CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(SurveyId, result.SurveyId);
        Assert.Equal("Queued", result.Status);
        Assert.Equal(1, result.StateVersion);
        Assert.Equal(UploadedAt, result.UploadedAtUtc);
        Assert.Null(result.CompletedAtUtc);
        Assert.Null(result.FailureCode);
        Assert.Equal(1, repository.GetCalls);
    }

    [Fact]
    public async Task GetAsync_NonOwnerReceivesNullWithoutRepositoryLookup()
    {
        var repository = new SurveyRepositoryDouble(CreateSurvey());
        var service = CreateService(repository, ownsProject: false);

        var result = await service.GetAsync(
            ProjectId,
            SurveyId,
            CancellationToken.None);

        Assert.Null(result);
        Assert.Equal(0, repository.GetCalls);
    }

    [Fact]
    public async Task GetAsync_MissingSurveyReturnsNull()
    {
        var repository = new SurveyRepositoryDouble(null);
        var service = CreateService(repository);

        var result = await service.GetAsync(
            ProjectId,
            SurveyId,
            CancellationToken.None);

        Assert.Null(result);
        Assert.Equal(1, repository.GetCalls);
    }

    [Fact]
    public async Task GetAsync_UnauthenticatedUserIsRejected()
    {
        var repository = new SurveyRepositoryDouble(CreateSurvey());
        var service = CreateService(
            repository,
            authenticated: false);

        await Assert.ThrowsAsync<UnauthenticatedAccessException>(
            () => service.GetAsync(
                ProjectId,
                SurveyId,
                CancellationToken.None));

        Assert.Equal(0, repository.GetCalls);
    }

    private static SurveyEntity CreateSurvey() =>
        SurveyEntity.CreateQueued(
            SurveyId,
            ProjectId,
            UserId,
            Guid.Parse("33333333-3333-3333-3333-333333333333"),
            "site-plan.pdf",
            "application/pdf",
            100,
            new string('a', 64),
            UploadedAt);

    private static SurveyStatusService CreateService(
        SurveyRepositoryDouble repository,
        bool ownsProject = true,
        bool authenticated = true) =>
        new(
            new CurrentUserDouble(authenticated ? UserId : null),
            new OwnershipGateDouble(ownsProject),
            repository);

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

    private sealed class SurveyRepositoryDouble(SurveyEntity? survey)
        : ISurveyRepository
    {
        public int GetCalls { get; private set; }

        public Task<SurveyEntity?> GetAsync(
            Guid projectId,
            Guid surveyId,
            CancellationToken cancellationToken)
        {
            GetCalls++;
            return Task.FromResult(
                survey?.ProjectId == projectId && survey.Id == surveyId
                    ? survey
                    : null);
        }

        public Task<SurveyEntity?> AddAsync(
            SurveyEntity value,
            CancellationToken cancellationToken) =>
            Task.FromResult<SurveyEntity?>(value);

        public Task<bool> UpdateAsync(
            SurveyEntity value,
            long expectedStateVersion,
            CancellationToken cancellationToken) =>
            Task.FromResult(false);
    }
}
