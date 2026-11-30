namespace BuildMind.Application.Features.Requirements.Contracts;

/// <summary>Owner-scoped catalogue discovery outcome. Only success may disclose catalogue content.</summary>
public sealed class RequirementCatalogueOperationResult
{
    public RequirementsOperationStatus Status { get; }
    public RequirementCatalogue? Catalogue { get; }

    public RequirementCatalogueOperationResult(RequirementsOperationStatus status, RequirementCatalogue? catalogue = null)
    {
        if (!Enum.IsDefined(status)) throw new ArgumentOutOfRangeException(nameof(status));
        if (status == RequirementsOperationStatus.Success ? catalogue is null : catalogue is not null)
            throw new ArgumentException("Only success requires and may contain a catalogue.", nameof(catalogue));
        if (status is RequirementsOperationStatus.NoSavedRevision or RequirementsOperationStatus.RevisionConflict
            or RequirementsOperationStatus.CatalogueConflict or RequirementsOperationStatus.ValidationFailed)
            throw new ArgumentException("The status is not valid for catalogue discovery.", nameof(status));
        Status = status;
        Catalogue = catalogue;
    }
}
