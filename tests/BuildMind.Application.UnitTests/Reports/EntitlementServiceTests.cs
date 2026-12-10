using BuildMind.Application.Features.Reports.Services;

namespace BuildMind.Application.UnitTests.Reports;

public sealed class EntitlementServiceTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-29T12:00:00Z");

    [Fact]
    public async Task Checkout_fails_closed_when_provider_not_configured()
    {
        var service = new EntitlementService(
            new FakeEntitlementStore(),
            new EntitlementOptions { EnforceReportDownloadGate = true, Provider = "none" },
            new FixedClock(Now));

        var result = await service.CheckoutAsync(Guid.NewGuid(), "SINGLE_REPORT", "pay-ref-12345", default);
        Assert.Equal(EntitlementActionStatus.ProviderNotConfigured, result.Status);
        Assert.Equal("PAYMENT_PROVIDER_NOT_CONFIGURED", result.Code);
    }

    [Fact]
    public async Task Report_download_gate_allows_when_disabled_and_consumes_when_enabled()
    {
        var store = new FakeEntitlementStore();
        var userId = Guid.NewGuid();
        var openService = new EntitlementService(
            store,
            new EntitlementOptions { EnforceReportDownloadGate = false, Provider = "none" },
            new FixedClock(Now));
        Assert.Equal(EntitlementActionStatus.Success,
            await openService.AuthorizeReportDownloadAsync(userId, Guid.NewGuid(), default));

        var gatedService = new EntitlementService(
            store,
            new EntitlementOptions { EnforceReportDownloadGate = true, Provider = "sandbox-verified" },
            new FixedClock(Now));

        Assert.Equal(EntitlementActionStatus.PaymentRequired,
            await gatedService.AuthorizeReportDownloadAsync(userId, Guid.NewGuid(), default));

        var checkout = await gatedService.CheckoutAsync(userId, "SINGLE_REPORT", "pay-ref-abcdef12", default);
        Assert.Equal(EntitlementActionStatus.Success, checkout.Status);
        Assert.Equal(1, checkout.Value!.RemainingReportCredits);

        Assert.Equal(EntitlementActionStatus.Success,
            await gatedService.AuthorizeReportDownloadAsync(userId, Guid.NewGuid(), default));
        Assert.Equal(EntitlementActionStatus.PaymentRequired,
            await gatedService.AuthorizeReportDownloadAsync(userId, Guid.NewGuid(), default));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeEntitlementStore : IEntitlementStore
    {
        private UserEntitlementView? _active;

        public Task<UserEntitlementView?> GetActiveAsync(Guid userId, DateTimeOffset nowUtc, bool enforcingGate, CancellationToken cancellationToken) =>
            Task.FromResult(_active?.UserId == userId ? _active : null);

        public Task<EntitlementResult<UserEntitlementView>> ActivateCheckoutAsync(
            Guid userId, SubscriptionPlanDto plan, string paymentReference, DateTimeOffset nowUtc, bool enforcingGate, CancellationToken cancellationToken)
        {
            _active = new UserEntitlementView(Guid.NewGuid(), userId, plan.Code, "Active", plan.ReportCredits,
                plan.ReportCredits is null, nowUtc, plan.DurationDays is { } d ? nowUtc.AddDays(d) : null, paymentReference, enforcingGate);
            return Task.FromResult(new EntitlementResult<UserEntitlementView>(EntitlementActionStatus.Success, _active));
        }

        public Task<EntitlementResult<UserEntitlementView>> AdminGrantAsync(
            Guid adminActorId, Guid targetUserId, SubscriptionPlanDto plan, int? creditsOverride, int? durationDaysOverride,
            string? reason, DateTimeOffset nowUtc, bool enforcingGate, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<EntitlementActionStatus> TryConsumeReportDownloadAsync(Guid userId, Guid reportId, DateTimeOffset nowUtc, CancellationToken cancellationToken)
        {
            if (_active is null || _active.UserId != userId || _active.RemainingReportCredits is <= 0)
                return Task.FromResult(EntitlementActionStatus.PaymentRequired);
            _active = _active with { RemainingReportCredits = _active.RemainingReportCredits - 1 };
            return Task.FromResult(EntitlementActionStatus.Success);
        }
    }
}
