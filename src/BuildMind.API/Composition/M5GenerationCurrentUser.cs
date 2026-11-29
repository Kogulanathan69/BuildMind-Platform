using BuildMind.API.Security;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.Planning;

namespace BuildMind.API.Composition;

// Per-DI-scope identity for the in-memory, server-issued queue. No AsyncLocal, no request-header override,
// no elevated roles, no persisted credentials. The DB session/account and project version are rechecked on writes.
internal sealed class M5GenerationCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    private readonly HttpContextCurrentUser request = new(accessor);
    private GenerationWorkItem? work;
    private static readonly IReadOnlySet<string> EmptyRoles = new HashSet<string>();
    internal void Bind(GenerationWorkItem item)
    {
        if (accessor.HttpContext is not null || work is not null || item.ActorId == Guid.Empty || item.SessionVersion is not > 0)
            throw new InvalidOperationException("Invalid background generation identity.");
        work = item;
    }
    public bool IsAuthenticated => work is not null || request.IsAuthenticated;
    public Guid? UserId => work?.ActorId ?? request.UserId;
    public long? SessionVersion => work?.SessionVersion ?? request.SessionVersion;
    public long? TokenVersion => SessionVersion;
    public IReadOnlySet<string> Roles => work is null ? request.Roles : EmptyRoles;
    public Guid GetRequiredUserId() => UserId ?? throw new UnauthenticatedAccessException();
}
