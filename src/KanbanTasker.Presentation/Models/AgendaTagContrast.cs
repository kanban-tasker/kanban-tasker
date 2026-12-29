using System.Globalization;

namespace KanbanTasker.Presentation.Models;

/// <summary>Selects solid black or white text by relative luminance for agenda tag chips.</summary>
public static class AgendaTagContrast
{
    public static string Foreground(string? color)
    {
        var hex = color?.Trim().TrimStart('#');
        if (hex?.Length != 6 || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            return "#000000";

        var luminance = Linear((rgb >> 16) & 255) * .2126
            + Linear((rgb >> 8) & 255) * .7152 + Linear(rgb & 255) * .0722;
        return (luminance + .05) / .05 >= 1.05 / (luminance + .05) ? "#000000" : "#ffffff";
    }

    private static double Linear(int channel)
    {
        var value = channel / 255d;
        return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
    }
}
