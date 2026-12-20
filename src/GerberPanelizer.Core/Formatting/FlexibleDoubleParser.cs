using System.Globalization;

namespace GerberPanelizer.Core.Formatting;

public static class FlexibleDoubleParser
{
    public static bool TryParse(string? text, out double value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim();
        if (trimmed.Contains('.') && trimmed.Contains(',')) return false;
        return double.TryParse(trimmed.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }
}
