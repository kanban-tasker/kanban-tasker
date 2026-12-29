using KanbanTasker.AI.Abstractions;
using KanbanTasker.Application.Ai.Region;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Application.Tests.Ai;

public sealed class AiRegionalPolicyTests
{
    [Theory]
    [InlineData("US", true, null)]
    [InlineData("GB", true, null)]
    [InlineData("AX", true, null)]
    [InlineData("UA", true, AiAvailabilityDto.Unsupported)]
    [InlineData("CN", true, AiAvailabilityDto.Unsupported)]
    [InlineData("RU", true, AiAvailabilityDto.Unsupported)]
    [InlineData("HK", true, AiAvailabilityDto.Unsupported)]
    [InlineData("PR", true, AiAvailabilityDto.Unsupported)]
    [InlineData("ZZ", true, AiAvailabilityDto.Unsupported)]
    [InlineData(null, true, AiAvailabilityDto.Unverified)]
    [InlineData("", true, AiAvailabilityDto.Unverified)]
    [InlineData("US", false, AiAvailabilityDto.Unavailable)]
    public void Reviewed_policy_is_explicit_and_fails_closed(string? country, bool ready, string? reason)
    {
        var policy = new AiRegionalPolicy(new Region(country, ready));
        var availability = policy.GetAvailability();
        Assert.Equal(reason is null, availability.Available);
        Assert.Equal(reason, availability.Reason);
        Assert.Equal(AiRegionalPolicy.Version, availability.PolicyVersion);
        if (reason is not null)
        {
            Assert.Throws<AiRegionDeniedException>(policy.EnsureNewWorkAllowed);
        }
    }

    [Fact]
    public async Task Dispatch_boundary_cannot_invoke_provider_from_an_unverified_request()
    {
        var inner = new RecordingProvider();
        var provider = new RegionGuardedAiProvider(inner, new AiRegionalPolicy(new Region(null, true)));
        await Assert.ThrowsAsync<AiRegionDeniedException>(() => provider.CompleteAsync(
            new AiChatRequest([]), [], (_, _) => throw new InvalidOperationException("No tool should execute")));
        Assert.Equal(0, inner.Calls);
    }

    private sealed class Region(string? country, bool ready) : IAiRegionContext
    {
        public AiRegionLocation Resolve() => new(country, ready);
    }

    private sealed class RecordingProvider : IAiProvider
    {
        public int Calls { get; private set; }

        public Task<AiChatResponse> CompleteAsync(AiChatRequest request, IReadOnlyList<AiToolDefinition> tools,
            Func<AiToolCall, CancellationToken, Task<AiToolResult>> executeToolAsync, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new AiChatResponse("reply", [], []));
        }
    }
}
