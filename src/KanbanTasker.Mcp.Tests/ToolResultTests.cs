using System.Text.Json;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.Application.Billing;
using KanbanTasker.Mcp.Mapping;
using ModelContextProtocol.Protocol;
using Xunit;

namespace KanbanTasker.Mcp.Tests;

public sealed class ToolResultTests
{
    [Theory]
    [InlineData(-10, 1)]
    [InlineData(0, 1)]
    [InlineData(120000, 60000)]
    public void RetryGuidanceIsBounded(int requested, int expected)
    {
        var failure = new DelegatedCapacityException(DelegatedCapacityKind.RateLimit, TimeSpan.FromMilliseconds(requested));

        Assert.Equal(expected, failure.RetryAfterMilliseconds);
        Assert.Throws<ArgumentOutOfRangeException>(() => new DelegatedCapacityException((DelegatedCapacityKind)(-1)));
    }

    [Theory]
    [InlineData(DelegatedCapacityKind.RateLimit, "throttled", "rate_limit")]
    [InlineData(DelegatedCapacityKind.ConcurrencyLimit, "throttled", "concurrency_limit")]
    [InlineData(DelegatedCapacityKind.DependencyUnavailable, "admission_unavailable", "dependency_unavailable")]
    public async Task CapacityErrorsPreserveSafeReasonAndBoundedRetryGuidance(
        DelegatedCapacityKind kind, string code, string capacityKind)
    {
        var result = await McpToolResults.ExecuteAsync(
            () => ValueTask.FromException<CallToolResult>(
                new DelegatedCapacityException(kind, TimeSpan.FromSeconds(17))),
            true,
            CancellationToken.None);

        AssertError(result, code);
        Assert.Equal(capacityKind, result.StructuredContent?.GetProperty("capacityKind").GetString());
        Assert.Equal(17000, result.StructuredContent?.GetProperty("retryAfterMilliseconds").GetInt32());
    }

    [Theory]
    [InlineData(false, "unavailable", "dependency_unavailable")]
    [InlineData(true, "unavailable", "dependency_unavailable")]
    [InlineData(false, "required", "plan_limit")]
    [InlineData(true, "limited", "plan_limit")]
    public async Task BillingDependencyFailureIsDistinctFromPlanDenial(bool mutation, string state, string code)
    {
        var result = await McpToolResults.ExecuteAsync(
            () => ValueTask.FromException<CallToolResult>(new BillingFeatureDeniedException(
                "workspace_access", "Private dependency detail", state, new IOException("Private upstream response"))),
            mutation,
            CancellationToken.None);

        AssertError(result, code);
        Assert.DoesNotContain("Private", JsonSerializer.Serialize(result));
    }

    [Fact]
    public async Task SuccessfulBoundedResultRetainsStructuredAndTextContent()
    {
        var expected = new CallToolResult
        {
            StructuredContent = JsonSerializer.SerializeToElement(new { id = 7 }),
            Content = [new TextContentBlock { Text = "Board 7" }]
        };

        var result = await McpToolResults.ExecuteAsync(() => ValueTask.FromResult(expected), false, CancellationToken.None);

        Assert.Same(expected, result);
    }

    [Theory]
    [InlineData(false, "operation_unavailable")]
    [InlineData(true, "operation_outcome_unknown")]
    public async Task UnexpectedFailureDoesNotLeakExceptionsOrClaimRollback(bool mutation, string code)
    {
        var result = await McpToolResults.ExecuteAsync(
            () => ValueTask.FromException<CallToolResult>(new IOException("secret-token connection-string task-text")),
            mutation,
            CancellationToken.None);

        AssertError(result, code);
        Assert.DoesNotContain("secret-token", JsonSerializer.Serialize(result));
    }

    [Fact]
    public async Task SdkErrorContentIsNotForwardedWithoutReview()
    {
        var result = await McpToolResults.ExecuteAsync(() => ValueTask.FromResult(new CallToolResult
        {
            IsError = true,
            Content = [new TextContentBlock { Text = "private exception details" }]
        }), false, CancellationToken.None);

        AssertError(result, "operation_unavailable");
        Assert.DoesNotContain("private exception", JsonSerializer.Serialize(result));
    }

    [Fact]
    public async Task GrantDenialHasAStableNonDisclosingError()
    {
        var result = await McpToolResults.ExecuteAsync(
            () => ValueTask.FromException<CallToolResult>(new DelegatedAccessDeniedException()),
            false,
            CancellationToken.None);

        AssertError(result, "access_denied");
    }

    [Fact]
    public async Task ResultBudgetCountsBothStructuredAndTextRepresentations()
    {
        var text = new string('x', 40_000);
        var result = await McpToolResults.ExecuteAsync(() => ValueTask.FromResult(new CallToolResult
        {
            StructuredContent = JsonSerializer.SerializeToElement(new { text }),
            Content = [new TextContentBlock { Text = text }]
        }), false, CancellationToken.None);

        AssertError(result, "result_too_large");
    }

    [Fact]
    public async Task OversizedMutationResultRequiresRecoveryInsteadOfSuggestingARepeat()
    {
        var result = await McpToolResults.ExecuteAsync(() => ValueTask.FromResult(new CallToolResult
        {
            Content = [new TextContentBlock { Text = new string('x', 70_000) }]
        }), true, CancellationToken.None);

        AssertError(result, "operation_outcome_unknown");
    }

    [Fact]
    public async Task CallerCancellationRemainsCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await McpToolResults.ExecuteAsync(
                () => ValueTask.FromCanceled<CallToolResult>(cancellation.Token),
                false,
                cancellation.Token));
    }

    private static void AssertError(CallToolResult result, string code)
    {
        Assert.True(result.IsError);
        Assert.Equal(code, result.StructuredContent?.GetProperty("code").GetString());
    }
}
