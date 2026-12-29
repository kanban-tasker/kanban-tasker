using Xunit;
using System.Net;
using System.Net.Http.Json;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.Ai;
using Microsoft.Extensions.Configuration;

namespace KanbanTasker.Presentation.Tests;

public sealed class LocalByokRegionTests
{
    [Fact]
    public async Task Denied_byok_preflight_sends_neither_key_nor_local_content_and_never_dispatches_tools()
    {
        using var http = new HttpClient(new Availability(new(false, AiAvailabilityDto.Unsupported, "test")))
            { BaseAddress = new("https://kanban.test/") };
        var provider = new LocalByokAiProvider(new Credentials(), new UnusedSettings(),
            new ConfigurationBuilder().Build(), new KanbanApiClient(http));
        await Assert.ThrowsAsync<AiRegionUnavailableException>(() => provider.CompleteAsync(
            new AiChatRequest([new("user", "private local task content")]), [],
            (_, _) => throw new InvalidOperationException("No tools should run")));
    }

    [Fact]
    public async Task LocalKeyUsesTheOperatorsAnonymousDecisionBeforeProviderSetup()
    {
        using var http = new HttpClient(new Availability(new(true, null, "operator-managed-v1")))
            { BaseAddress = new("https://kanban.test/") };
        var provider = new LocalByokAiProvider(new Credentials(), new UnusedSettings(),
            new ConfigurationBuilder().Build(), new KanbanApiClient(http));

        // Stop at model selection. No real provider is constructed and no API key leaves the test.
        var stop = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.CompleteAsync(
            new AiChatRequest([new("user", "private local task content")]), [],
            (_, _) => throw new InvalidOperationException("No tools should run")));
        Assert.Equal("Provider configuration must not be reached", stop.Message);
    }

    private sealed class Availability(AiAvailabilityDto decision) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://kanban.test/api/v1/ai/availability", request.RequestUri!.ToString());
            Assert.Null(request.Headers.Authorization);
            Assert.Null(request.Content);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(decision)
            });
        }
    }

    private sealed class Credentials : ILocalOpenAiCredentialService
    {
        public bool HasApiKey() => true;
        public Task<string?> GetApiKeyAsync() => Task.FromResult<string?>("synthetic-never-transmitted-key");
        public Task SaveApiKeyAsync(string key) => throw new InvalidOperationException();
        public Task ClearApiKeyAsync() => throw new InvalidOperationException();
    }

    private sealed class UnusedSettings : ISettingsService
    {
        public event EventHandler<string>? SettingChanged { add { } remove { } }
        public T Get<T>(string key, T defaultValue) => throw new InvalidOperationException("Provider configuration must not be reached");
        public void Set<T>(string key, T value) => throw new InvalidOperationException();
    }
}
