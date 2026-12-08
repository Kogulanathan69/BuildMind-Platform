using System.Text.RegularExpressions;
using BuildMind.Application.Features.PlanEditor.Integration;

namespace BuildMind.Infrastructure.CaptainIntegration;

/// <summary>
/// Request-scoped record of why the Captain AI proposal port rejected an instruction. The M3 orchestration reports
/// every rejection as <c>AI_PROPOSAL_INVALID</c>; the Captain endpoint uses this to return the specific, stable code
/// (for example <c>AMBIGUOUS_TARGET</c> or <c>MODEL_DECLINED_OR_INVALID</c>) without changing the M3 contract.
/// </summary>
public sealed partial class AiProposalRejectionContext
{
    public string? Code { get; private set; }

    /// <summary>The port's own plain-language reasons (code + message) for rejecting the instruction.</summary>
    public IReadOnlyList<(string Code, string Message)> Reasons { get; private set; } = [];

    public void RecordReasons(IEnumerable<BuildMind.Application.Features.PlanEditor.Contracts.PlanEditDiagnosticDto> diagnostics) =>
        Reasons = ReasonFilter.Safe(diagnostics.Select(d => (d.Code, d.Message)));

    /// <summary>The single command the provider proposed (before server validation), for transparency in responses.</summary>
    public ProposedCommandSummary? Proposed { get; private set; }

    public void RecordProposal(BuildMind.Application.Features.PlanEditor.Contracts.PlanEditCommandDto command) =>
        Proposed = new ProposedCommandSummary(command.CommandType, command.TargetId, command.Payload);

    /// <summary>Records a port-defined code; anything that is not an upper-case constant identifier is ignored.</summary>
    public void Record(string? code)
    {
        if (code is not null && CodePattern().IsMatch(code)) Code = code;
    }

    [GeneratedRegex("^[A-Z][A-Z_]{2,63}$")]
    private static partial Regex CodePattern();
}

/// <summary>Decorates the configured Captain proposal port and records rejection codes into the request scope.</summary>
public sealed class RecordingAiEditProposalPort(IAiEditProposalPort inner, AiProposalRejectionContext rejections) : IAiEditProposalPort
{
    public async Task<AiEditProposal> ProposeAsync(Guid projectId, Guid planId, Guid baseRevisionId, string customerInstruction,
        string correlationId, CancellationToken cancellationToken)
    {
        var proposal = await inner.ProposeAsync(projectId, planId, baseRevisionId, customerInstruction, correlationId, cancellationToken)
            .ConfigureAwait(false);
        if (proposal is { Status: AiEditProposalStatus.Rejected, Diagnostics: { Count: > 0 } diagnostics })
        {
            rejections.Record(diagnostics[0]?.Code);
            rejections.RecordReasons(diagnostics.Where(d => d is not null));
        }
        if (proposal is { Status: AiEditProposalStatus.Proposed, Commands: [{ } command] })
            rejections.RecordProposal(command);
        return proposal;
    }
}

/// <summary>What the AI provider proposed: command type, target id and the server-computed bounded payload.</summary>
public sealed record ProposedCommandSummary(string CommandType, Guid? TargetId, System.Text.Json.JsonElement Payload);

/// <summary>Keeps only well-formed reason codes and bounded plain-text messages before they are echoed to a client.</summary>
public static partial class ReasonFilter
{
    public static IReadOnlyList<(string Code, string Message)> Safe(IEnumerable<(string Code, string Message)> reasons) =>
        reasons.Where(r => r.Code is not null && Code().IsMatch(r.Code))
            .Select(r => (r.Code, (r.Message ?? "").Length > 300 ? r.Message![..300] : r.Message ?? ""))
            .DistinctBy(r => r.Code).Take(6).ToArray();

    [GeneratedRegex("^[A-Z][A-Z_]{2,63}$")]
    private static partial Regex Code();
}
