using BuildMind.Application.Features.Reports.Services;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Records.Administration;
using BuildMind.Infrastructure.Persistence.Repositories.Identity;
using BuildMind.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.CaptainIntegration;

internal sealed class MySqlEntitlementStore(BuildMindDbContext context, TransactionRunner transactions) : IEntitlementStore
{
    public async Task<UserEntitlementView?> GetActiveAsync(Guid userId, DateTimeOffset nowUtc, bool enforcingGate, CancellationToken cancellationToken)
    {
        var row = await context.Set<SubscriptionEntitlementRecord>().AsNoTracking()
            .Where(e => e.UserId == userId && e.Status == "Active"
                && (e.ExpiresAtUtc == null || e.ExpiresAtUtc > nowUtc)
                && (e.RemainingReportCredits == null || e.RemainingReportCredits > 0))
            .OrderByDescending(e => e.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return row is null ? null : Map(row, enforcingGate);
    }

    public async Task<EntitlementResult<UserEntitlementView>> ActivateCheckoutAsync(
        Guid userId,
        SubscriptionPlanDto plan,
        string paymentReference,
        DateTimeOffset nowUtc,
        bool enforcingGate,
        CancellationToken cancellationToken)
    {
        try
        {
            return await transactions.ExecuteAsync(async inner =>
            {
                if (await SessionSql.LockAccountAsync(context, userId, inner).ConfigureAwait(false) is not { IsActive: true })
                    return new EntitlementResult<UserEntitlementView>(EntitlementActionStatus.NotFound, Code: "ACCOUNT_NOT_FOUND");

                var existing = await context.Set<SubscriptionEntitlementRecord>().AsNoTracking()
                    .SingleOrDefaultAsync(e => e.UserId == userId && e.PaymentReference == paymentReference, inner)
                    .ConfigureAwait(false);
                if (existing is not null)
                {
                    if (!string.Equals(existing.PlanCode, plan.Code, StringComparison.Ordinal))
                        return new EntitlementResult<UserEntitlementView>(EntitlementActionStatus.Conflict, Code: "PAYMENT_REFERENCE_CONFLICT");
                    return new EntitlementResult<UserEntitlementView>(EntitlementActionStatus.Success, Map(existing, enforcingGate));
                }

                await RevokeActiveAsync(userId, nowUtc, inner).ConfigureAwait(false);
                var record = new SubscriptionEntitlementRecord
                {
                    Id = Guid.NewGuid(),
                    UserId = userId,
                    PlanCode = plan.Code,
                    Status = "Active",
                    RemainingReportCredits = plan.ReportCredits,
                    ValidFromUtc = nowUtc,
                    ExpiresAtUtc = plan.DurationDays is { } days ? nowUtc.AddDays(days) : null,
                    PaymentReference = paymentReference,
                    GrantedByActorId = null,
                    CreatedAtUtc = nowUtc,
                    UpdatedAtUtc = nowUtc,
                    RowVersion = 1,
                };
                context.Add(record);
                SecurityEvents.Add(context, userId, "SUBSCRIPTION_ACTIVATED", new { planCode = plan.Code, paymentReference }, nowUtc);
                await context.SaveChangesAsync(inner).ConfigureAwait(false);
                return new EntitlementResult<UserEntitlementView>(EntitlementActionStatus.Success, Map(record, enforcingGate));
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            context.ChangeTracker.Clear();
        }
    }

    public async Task<EntitlementResult<UserEntitlementView>> AdminGrantAsync(
        Guid adminActorId,
        Guid targetUserId,
        SubscriptionPlanDto plan,
        int? creditsOverride,
        int? durationDaysOverride,
        string? reason,
        DateTimeOffset nowUtc,
        bool enforcingGate,
        CancellationToken cancellationToken)
    {
        try
        {
            return await transactions.ExecuteAsync(async inner =>
            {
                if ((await SessionSql.LockUserAsync(context, targetUserId, inner).ConfigureAwait(false)).Count == 0)
                    return new EntitlementResult<UserEntitlementView>(EntitlementActionStatus.NotFound, Code: "USER_NOT_FOUND");

                var userExists = await context.Set<UserRecord>().AsNoTracking()
                    .AnyAsync(u => u.Id == targetUserId, inner).ConfigureAwait(false);
                if (!userExists)
                    return new EntitlementResult<UserEntitlementView>(EntitlementActionStatus.NotFound, Code: "USER_NOT_FOUND");

                await RevokeActiveAsync(targetUserId, nowUtc, inner).ConfigureAwait(false);
                var credits = creditsOverride ?? plan.ReportCredits;
                var duration = durationDaysOverride ?? plan.DurationDays;
                var record = new SubscriptionEntitlementRecord
                {
                    Id = Guid.NewGuid(),
                    UserId = targetUserId,
                    PlanCode = plan.Code,
                    Status = plan.Code == EntitlementService.FreePlan.Code ? "Revoked" : "Active",
                    RemainingReportCredits = credits,
                    ValidFromUtc = nowUtc,
                    ExpiresAtUtc = duration is { } d ? nowUtc.AddDays(d) : null,
                    PaymentReference = "admin-grant:" + Guid.NewGuid().ToString("N"),
                    GrantedByActorId = adminActorId,
                    CreatedAtUtc = nowUtc,
                    UpdatedAtUtc = nowUtc,
                    RowVersion = 1,
                };
                context.Add(record);
                await AdminAudit.AppendAsync(context, adminActorId, "ENTITLEMENT_GRANTED", "USER", targetUserId.ToString("D"),
                    string.IsNullOrWhiteSpace(reason) ? "D314 entitlement grant" : reason.Trim(),
                    new { planCode = plan.Code, credits, durationDays = duration }, nowUtc, inner).ConfigureAwait(false);
                await context.SaveChangesAsync(inner).ConfigureAwait(false);
                return new EntitlementResult<UserEntitlementView>(EntitlementActionStatus.Success, Map(record, enforcingGate));
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            context.ChangeTracker.Clear();
        }
    }

    public async Task<EntitlementActionStatus> TryConsumeReportDownloadAsync(
        Guid userId, Guid reportId, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        try
        {
            return await transactions.ExecuteAsync(async inner =>
            {
                await SessionSql.LockUserAsync(context, userId, inner).ConfigureAwait(false);
                var rows = await context.Set<SubscriptionEntitlementRecord>()
                    .Where(e => e.UserId == userId && e.Status == "Active"
                        && (e.ExpiresAtUtc == null || e.ExpiresAtUtc > nowUtc))
                    .OrderByDescending(e => e.CreatedAtUtc)
                    .ToListAsync(inner)
                    .ConfigureAwait(false);

                foreach (var row in rows)
                {
                    if (row.RemainingReportCredits is null)
                    {
                        SecurityEvents.Add(context, userId, "REPORT_ENTITLEMENT_USED", new { reportId, planCode = row.PlanCode }, nowUtc);
                        await context.SaveChangesAsync(inner).ConfigureAwait(false);
                        return EntitlementActionStatus.Success;
                    }

                    if (row.RemainingReportCredits > 0)
                    {
                        var remaining = row.RemainingReportCredits.Value - 1;
                        row.RemainingReportCredits = remaining;
                        row.UpdatedAtUtc = nowUtc;
                        row.RowVersion++;
                        if (remaining == 0)
                            row.Status = "Expired";
                        SecurityEvents.Add(context, userId, "REPORT_ENTITLEMENT_CONSUMED", new { reportId, remaining }, nowUtc);
                        await context.SaveChangesAsync(inner).ConfigureAwait(false);
                        return EntitlementActionStatus.Success;
                    }
                }

                return EntitlementActionStatus.PaymentRequired;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            context.ChangeTracker.Clear();
        }
    }

    private Task<int> RevokeActiveAsync(Guid userId, DateTimeOffset nowUtc, CancellationToken inner) =>
        context.Set<SubscriptionEntitlementRecord>()
            .Where(e => e.UserId == userId && e.Status == "Active")
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Status, "Revoked")
                .SetProperty(e => e.UpdatedAtUtc, nowUtc)
                .SetProperty(e => e.RowVersion, e => e.RowVersion + 1), inner);

    private static UserEntitlementView Map(SubscriptionEntitlementRecord r, bool enforcingGate) =>
        new(r.Id, r.UserId, r.PlanCode, r.Status, r.RemainingReportCredits, r.RemainingReportCredits is null && r.PlanCode != EntitlementService.FreePlan.Code,
            r.ValidFromUtc, r.ExpiresAtUtc, r.PaymentReference, enforcingGate);
}
