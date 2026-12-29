using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace KanbanTasker.WinUI.Controls;

public sealed class DescriptionPreviewInput : NumberBox
{
    private readonly ISettingsService _settings = App.Current.ServiceHost.Services.GetRequiredService<ISettingsService>();
    private bool _updating;
    public static readonly DependencyProperty ScopeProperty = DependencyProperty.Register(nameof(Scope), typeof(DescriptionPreviewScope),
        typeof(DescriptionPreviewInput), new PropertyMetadata(DescriptionPreviewScope.Board, (sender, _) => ((DescriptionPreviewInput)sender).Update()));
    public DescriptionPreviewScope Scope { get => (DescriptionPreviewScope)GetValue(ScopeProperty); set => SetValue(ScopeProperty, value); }

    public DescriptionPreviewInput()
    {
        Minimum = 1; Maximum = 10; SmallChange = 1; LargeChange = 1;
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline;
        MinWidth = 130;
        Loaded += (_, _) => { _settings.SettingChanged += Changed; Update(); };
        Unloaded += (_, _) => _settings.SettingChanged -= Changed;
        ValueChanged += (_, _) =>
        {
            if (_updating) return;
            new DescriptionPreviewPreferences(_settings).Write(Scope, Value);
            Update();
        };
    }
    private void Changed(object? sender, string key) { if (key == DescriptionPreviewPreferences.Key(Scope)) Update(); }
    private void Update()
    {
        _updating = true;
        Value = new DescriptionPreviewPreferences(_settings).Read(Scope);
        AutomationProperties.SetName(this, Scope == DescriptionPreviewScope.Board ? "Board card lines" : "Detailed agenda lines");
        _updating = false;
    }
}
