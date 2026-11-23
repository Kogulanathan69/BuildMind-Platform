using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;

namespace BuildMind.Application.Features.PlanEditor.Confirmation;

public interface IFinalPlanConfirmationApplicationFacade
{
    Task<ConfirmationResult> ConfirmAsync(
        ConfirmPlanCommand command,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Unregistered application boundary that supplies the trusted current actor to the existing
/// final-confirmation eligibility and orchestration service. It deliberately selects no persistence
/// adapter, lifecycle policy, HTTP contract, report transport, or production registration.
/// </summary>
public sealed class FinalPlanConfirmationApplicationFacade(
    ICurrentUser currentUser,
    FinalPlanConfirmationService confirmations) : IFinalPlanConfirmationApplicationFacade
{
    private readonly ICurrentUser currentUser =
        currentUser ?? throw new ArgumentNullException(nameof(currentUser));

    private readonly FinalPlanConfirmationService confirmations =
        confirmations ?? throw new ArgumentNullException(nameof(confirmations));

    public async Task<ConfirmationResult> ConfirmAsync(
        ConfirmPlanCommand command,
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
            return new ConfirmationResult(ConfirmationStatus.Unauthorized);
        }

        cancellationToken.ThrowIfCancellationRequested();

        return await confirmations
            .ConfirmAsync(command, actorId, cancellationToken)
            .ConfigureAwait(false);
    }
}
