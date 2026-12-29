using System.Reflection;
using KanbanTasker.Presentation.ViewModels;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class SettingsPersonalStorageTests
{
    [Theory]
    [InlineData("free", "Free Cloud")]
    [InlineData("FREE", "Free Cloud")]
    [InlineData("Free Cloud", "Free Cloud")]
    [InlineData("personal_monthly", "Personal Monthly")]
    [InlineData("Personal Monthly", "Personal Monthly")]
    [InlineData("", "No active plan")]
    public void PlanDisplayName_UsesConsistentNamesWithoutChangingKnownPresentation(string value, string expected)
    {
        var method = typeof(AccountPlanViewModel).GetMethod(
            "FormatPlanDisplayName", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);
        Assert.Equal(expected, method.Invoke(null, [value]));
    }

    [Fact]
    public void MissingPlanOption_PresentsTwentyFiveGbPersonalStorage()
    {
        var method = typeof(AccountPlanViewModel).GetMethod(
            "BuildPersonalBenefitLines", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);
        var benefits = Assert.IsAssignableFrom<IReadOnlyList<string>>(method.Invoke(null, [null]));
        Assert.Contains("25 GB account attachment storage", benefits);
        Assert.DoesNotContain("10 GB account attachment storage", benefits);
        Assert.DoesNotContain("5 GB account attachment storage", benefits);
    }
}
