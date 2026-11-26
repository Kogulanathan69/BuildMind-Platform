using BuildMind.Application.Abstractions.Errors;

namespace BuildMind.Application.Features.Land.Errors;

public sealed class LandRevisionConflictException : Exception
{
    public LandRevisionConflictException()
        : base(SharedErrorCodes.RevisionConflict)
    {
    }

    public string Code => SharedErrorCodes.RevisionConflict;
}
