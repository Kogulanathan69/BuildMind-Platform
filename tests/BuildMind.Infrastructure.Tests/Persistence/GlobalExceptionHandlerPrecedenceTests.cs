using BuildMind.API.Errors;
using BuildMind.Infrastructure.Persistence.Transactions;
using BuildMind.Infrastructure.Tests.Support;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BuildMind.Infrastructure.Tests.Persistence;

public sealed class GlobalExceptionHandlerPrecedenceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Aborted_request_preserves_uncertainty_logging(bool rollback)
    {
        await using var factory = new BuildMindApiFactory("Development");
        using var scope = factory.Services.CreateScope();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var context = new DefaultHttpContext
        {
            RequestServices = scope.ServiceProvider,
            RequestAborted = cancellation.Token
        };

        context.Request.Method = "GET";
        context.Request.Path = "/synthetic-precedence";
        context.Response.Body = new MemoryStream();

        using var handlerLoggerFactory = LoggerFactory.Create(logging =>
            logging.AddProvider(factory.Logs));
        var handler = ActivatorUtilities.CreateInstance<GlobalExceptionHandler>(
            scope.ServiceProvider,
            handlerLoggerFactory.CreateLogger<GlobalExceptionHandler>());

        var secret = SyntheticTestEndpoints.SyntheticSecret;

        Exception uncertainty = rollback
            ? new TransactionRollbackUncertainException(
                new InvalidOperationException(secret),
                new IOException(secret))
            : new TransactionOutcomeUnknownException(
                new IOException(secret));

        var error = new OperationCanceledException(
            secret, uncertainty, cancellation.Token);

        var handled = await handler.TryHandleAsync(
            context, error, cancellation.Token);

        Assert.True(handled);
        Assert.Equal(499, context.Response.StatusCode);
        Assert.Equal(0L, context.Response.Body.Length);

        var entries = factory.Logs.Entries
            .Where(e => e.Category ==
                typeof(GlobalExceptionHandler).FullName)
            .ToArray();

        var expectedKind = rollback
            ? "RollbackUnconfirmed"
            : "TransactionOutcomeUnknown";

        Assert.All(entries, entry =>
        {
            Assert.Null(entry.ExceptionObject);
            Assert.DoesNotContain(secret, entry.AllText);
        });

        Assert.Contains(entries, entry =>
            entry.Level == LogLevel.Error &&
            entry.Properties.TryGetValue(
                "FailureKind", out var kind) &&
            kind == expectedKind);
    }

    [Fact]
    public async Task Ordinary_client_cancellation_remains_499()
    {
        await using var factory = new BuildMindApiFactory("Development");
        using var scope = factory.Services.CreateScope();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var context = new DefaultHttpContext
        {
            RequestServices = scope.ServiceProvider,
            RequestAborted = cancellation.Token
        };

        context.Response.Body = new MemoryStream();

        using var handlerLoggerFactory = LoggerFactory.Create(logging =>
            logging.AddProvider(factory.Logs));
        var handler = ActivatorUtilities.CreateInstance<GlobalExceptionHandler>(
            scope.ServiceProvider,
            handlerLoggerFactory.CreateLogger<GlobalExceptionHandler>());

        var handled = await handler.TryHandleAsync(
            context,
            new OperationCanceledException(cancellation.Token),
            cancellation.Token);

        Assert.True(handled);
        Assert.Equal(499, context.Response.StatusCode);
        Assert.Equal(0L, context.Response.Body.Length);

        Assert.DoesNotContain(factory.Logs.Entries, entry =>
            entry.Category ==
                typeof(GlobalExceptionHandler).FullName &&
            entry.Properties.ContainsKey("FailureKind"));
    }
}
