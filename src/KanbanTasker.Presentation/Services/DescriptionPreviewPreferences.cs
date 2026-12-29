using System;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

public enum DescriptionPreviewScope { Board, Agenda }

public sealed class DescriptionPreviewPreferences(ISettingsService settings)
{
    public static string Key(DescriptionPreviewScope scope) => $"DescriptionPreview.{scope}";
    public static int Default(DescriptionPreviewScope scope) => scope == DescriptionPreviewScope.Board ? 2 : 4;
    public static int Normalize(double value, int fallback) => double.IsFinite(value)
        ? (int)Math.Clamp(Math.Truncate(value), 1, 10) : fallback;
    public int Read(DescriptionPreviewScope scope) => Normalize(settings.Get(Key(scope), Default(scope)), Default(scope));
    public void Write(DescriptionPreviewScope scope, double value) => settings.Set(Key(scope), Normalize(value, Read(scope)));
}
