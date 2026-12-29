using System.Xml.Linq;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class AiContextNavigationBindingTests
{
    [Theory]
    [InlineData("PreviousContextsCommand", "Earlier Kora context boards")]
    [InlineData("LoadMoreContextsCommand", "Next or retry Kora context boards")]
    [InlineData("RefreshContextsCommand", "Beginning of Kora context boards")]
    public void BothContextLayoutsExposeAccessibleReversibleCommands(string command, string accessibleName)
    {
        using var source = typeof(AiContextNavigationBindingTests).Assembly
            .GetManifestResourceStream("WinUi.AiAssistantView.Xaml");
        Assert.NotNull(source);
        var view = XDocument.Load(source);
        var controls = view.Descendants()
            .Where(element => element.Attribute("Command")?.Value == $"{{Binding {command}}}")
            .ToArray();

        Assert.Equal(2, controls.Length);
        Assert.All(controls, control =>
            Assert.Equal(accessibleName, control.Attribute("AutomationProperties.Name")?.Value));
    }
}
