namespace BuildMind.Application.Features.Reports.Services;

public sealed record SubscriptionPlanDto(
    string Code,
    string Name,
    string Currency,
    int PriceLkr,
    int? ReportCredits,
    int? DurationDays,
    string Description);

public sealed record UserEntitlementView(
    Guid? EntitlementId,
    Guid UserId,
    string PlanCode,
    string Status,
    int? RemainingReportCredits,
    bool Unlimited,
    DateTimeOffset? ValidFromUtc,
    DateTimeOffset? ExpiresAtUtc,
    string? PaymentReference,
    bool EnforcingReportDownloadGate);

public enum EntitlementActionStatus
{
    Success,
    Unauthenticated,
    InvalidRequest,
    NotFound,
    PaymentRequired,
    ProviderNotConfigured,
    Conflict,
}

public sealed record EntitlementResult<T>(
    EntitlementActionStatus Status,
    T? Value = default,
    string? Code = null);

public sealed class EntitlementOptions
{
    public const string SectionName = "CaptainIntegration:Entitlements";

    /// <summary>When true, downloading a preliminary PDF report requires an active paid/granted entitlement.</summary>
    public bool EnforceReportDownloadGate { get; init; }

    /// <summary>Payment checkout provider ("none" fails closed; "sandbox-verified" allows local verified checkout).</summary>
    public string Provider { get; init; } = "none";
}

public interface IEntitlementStore
{
    Task<UserEntitlementView?> GetActiveAsync(Guid userId, DateTimeOffset nowUtc, bool enforcingGate, CancellationToken cancellationToken);

    Task<EntitlementResult<UserEntitlementView>> ActivateCheckoutAsync(
        Guid userId,
        SubscriptionPlanDto plan,
        string paymentReference,
        DateTimeOffset nowUtc,
        bool enforcingGate,
        CancellationToken cancellationToken);

    Task<EntitlementResult<UserEntitlementView>> AdminGrantAsync(
        Guid adminActorId,
        Guid targetUserId,
        SubscriptionPlanDto plan,
        int? creditsOverride,
        int? durationDaysOverride,
        string? reason,
        DateTimeOffset nowUtc,
        bool enforcingGate,
        CancellationToken cancellationToken);

    Task<EntitlementActionStatus> TryConsumeReportDownloadAsync(
        Guid userId,
        Guid reportId,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken);
}

/// <summary>D314 subscription plans, checkout activation, admin entitlement grants, and report download gating.</summary>
public sealed class EntitlementService(
    IEntitlementStore store,
    EntitlementOptions options,
    TimeProvider time)
{
    public static readonly SubscriptionPlanDto FreePlan = new(
        "FREE", "Free Preview", "LKR", 0, 0, null,
        "2D land feasibility, generation, manual editing, and report preview without paid PDF export credits.");

    public static readonly SubscriptionPlanDto SingleReportPlan = new(
        "SINGLE_REPORT", "Single Preliminary Report Pack", "LKR", 2500, 1, 365,
        "1 preliminary planning PDF download credit valid for 365 days.");

    public static readonly SubscriptionPlanDto ProMonthlyPlan = new(
        "PRO_MONTHLY", "Pro Monthly Unlimited", "LKR", 7500, null, 30,
        "Unlimited preliminary PDF downloads for 30 days.");

    private static readonly IReadOnlyDictionary<string, SubscriptionPlanDto> Plans =
        new Dictionary<string, SubscriptionPlanDto>(StringComparer.OrdinalIgnoreCase)
        {
            [FreePlan.Code] = FreePlan,
            [SingleReportPlan.Code] = SingleReportPlan,
            [ProMonthlyPlan.Code] = ProMonthlyPlan,
        };

    public IReadOnlyList<SubscriptionPlanDto> GetPlans() =>
        [FreePlan, SingleReportPlan, ProMonthlyPlan];

    public async Task<EntitlementResult<UserEntitlementView>> GetMyEntitlementAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty)
            return new(EntitlementActionStatus.Unauthenticated, Code: "UNAUTHENTICATED");

        var now = time.GetUtcNow();
        var active = await store.GetActiveAsync(userId, now, options.EnforceReportDownloadGate, cancellationToken)
            .ConfigureAwait(false);
        return new(EntitlementActionStatus.Success, active ?? new UserEntitlementView(
            null, userId, FreePlan.Code, "Active", 0, false, null, null, null, options.EnforceReportDownloadGate));
    }

    public async Task<EntitlementResult<UserEntitlementView>> CheckoutAsync(
        Guid userId, string? planCode, string? paymentReference, CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty)
            return new(EntitlementActionStatus.Unauthenticated, Code: "UNAUTHENTICATED");

        if (!string.Equals(options.Provider, "sandbox-verified", StringComparison.OrdinalIgnoreCase))
            return new(EntitlementActionStatus.ProviderNotConfigured, Code: "PAYMENT_PROVIDER_NOT_CONFIGURED");

        if (string.IsNullOrWhiteSpace(planCode) || !Plans.TryGetValue(planCode.Trim(), out var plan) || plan.Code == FreePlan.Code)
            return new(EntitlementActionStatus.InvalidRequest, Code: "SUBSCRIPTION_PLAN_INVALID");

        var trimmedRef = (paymentReference ?? "").Trim();
        if (trimmedRef.Length is < 8 or > 128)
            return new(EntitlementActionStatus.InvalidRequest, Code: "PAYMENT_REFERENCE_INVALID");

        return await store.ActivateCheckoutAsync(
                userId, plan, trimmedRef, time.GetUtcNow(), options.EnforceReportDownloadGate, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<EntitlementResult<UserEntitlementView>> AdminGrantAsync(
        Guid adminActorId, Guid targetUserId, string? planCode, int? creditsOverride, int? durationDaysOverride,
        string? reason, CancellationToken cancellationToken)
    {
        if (adminActorId == Guid.Empty)
            return new(EntitlementActionStatus.Unauthenticated, Code: "UNAUTHENTICATED");

        if (targetUserId == Guid.Empty || string.IsNullOrWhiteSpace(planCode) || !Plans.TryGetValue(planCode.Trim(), out var plan))
            return new(EntitlementActionStatus.InvalidRequest, Code: "ENTITLEMENT_REQUEST_INVALID");

        if (creditsOverride is < 0 || durationDaysOverride is < 1 or > 3650)
            return new(EntitlementActionStatus.InvalidRequest, Code: "ENTITLEMENT_REQUEST_INVALID");

        return await store.AdminGrantAsync(
                adminActorId, targetUserId, plan, creditsOverride, durationDaysOverride, reason,
                time.GetUtcNow(), options.EnforceReportDownloadGate, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<EntitlementActionStatus> AuthorizeReportDownloadAsync(
        Guid userId, Guid reportId, CancellationToken cancellationToken)
    {
        if (!options.EnforceReportDownloadGate)
            return EntitlementActionStatus.Success;

        if (userId == Guid.Empty || reportId == Guid.Empty)
            return EntitlementActionStatus.Unauthenticated;

        return await store.TryConsumeReportDownloadAsync(userId, reportId, time.GetUtcNow(), cancellationToken)
            .ConfigureAwait(false);
    }
}
