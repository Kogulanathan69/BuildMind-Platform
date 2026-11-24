using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;

namespace BuildMind.Application.Features.PlanEditor.Editing;

public interface IAiEditApplicationFacade
{
    Task<AiEditOrchestrationResult> PreviewAsync(
        AiEditPreviewCommand command,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Unregistered application boundary that supplies the trusted current actor to the existing AI-edit
/// orchestration. It does not register an AI provider, persistence adapter, HTTP route, or production service.
/// </summary>
public sealed class AiEditApplicationFacade(
    ICurrentUser currentUser,
    AiEditOrchestrationService aiEdits) : IAiEditApplicationFacade
{
    private readonly ICurrentUser currentUser =
        currentUser ?? throw new ArgumentNullException(nameof(currentUser));

    private readonly AiEditOrchestrationService aiEdits =
        aiEdits ?? throw new ArgumentNullException(nameof(aiEdits));

    public async Task<AiEditOrchestrationResult> PreviewAsync(
        AiEditPreviewCommand command,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(command);

        Guid actorId;
        try
        {
            actorId = currentUser.GetRequiredUserId();
        }
        catch (UnauthenticatedAccessException)
        {
            return new AiEditOrchestrationResult(AiEditOrchestrationStatus.Unauthorized);
        }

        cancellationToken.ThrowIfCancellationRequested();

        return await aiEdits
            .PreviewAsync(command, actorId, cancellationToken)
            .ConfigureAwait(false);
    }
}
