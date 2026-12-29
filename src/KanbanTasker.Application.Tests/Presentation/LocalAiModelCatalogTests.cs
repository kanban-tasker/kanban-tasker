using KanbanTasker.Presentation.Models;
using Xunit;

namespace KanbanTasker.Application.Tests.Presentation;

public sealed class LocalAiModelCatalogTests
{
    [Theory]
    [InlineData("gpt-5-mini", "gpt-5-mini")]
    [InlineData("gpt-5", "gpt-5")]
    [InlineData("gpt-5-nano", "gpt-5-nano")]
    [InlineData(" GPT-5 ", "gpt-5")]
    public void NormalizeModelId_PreservesSupportedIds(string value, string expected)
    {
        Assert.Equal(expected, LocalAiModelCatalog.NormalizeModelId(value));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("gpt-5.5")]
    [InlineData("gpt-4o-mini")]
    [InlineData("some-custom-model")]
    public void NormalizeModelId_FallsBackToDefaultForUnsupportedIds(string? value)
    {
        Assert.Equal(LocalAiModelCatalog.DefaultModelId, LocalAiModelCatalog.NormalizeModelId(value));
    }

    [Fact]
    public void Options_ExposeOnlyVerifiedLocalByokModels()
    {
        Assert.Collection(
            LocalAiModelCatalog.Options,
            option =>
            {
                Assert.Equal("gpt-5-mini", option.ModelId);
                Assert.Equal("GPT-5 mini (recommended)", option.DisplayName);
            },
            option =>
            {
                Assert.Equal("gpt-5", option.ModelId);
                Assert.Equal("GPT-5", option.DisplayName);
            },
            option =>
            {
                Assert.Equal("gpt-5-nano", option.ModelId);
                Assert.Equal("GPT-5 nano", option.DisplayName);
            });
    }
}
