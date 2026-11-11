using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FreeSpace.Domain.Common;

namespace FreeSpace.Domain.Qr;

/// <summary>Renders a <see cref="QrCodeMatrix"/> as a compact, scalable SVG document.</summary>
public static partial class QrSvgRenderer
{
    public const int DefaultQuietZoneModules = 4;
    public const int MaximumQuietZoneModules = 16;
    public const string DefaultDarkColor = "#3b2a24";
    public const string DefaultLightColor = "#fffaf5";

    /// <param name="quietZoneModules">Light border width in modules (the standard requires at least 4).</param>
    /// <param name="darkColor">CSS hex color (#rgb, #rrggbb or #rrggbbaa) of the modules.</param>
    /// <param name="lightColor">CSS hex color of the background.</param>
    public static string Render(
        QrCodeMatrix matrix,
        int quietZoneModules = DefaultQuietZoneModules,
        string darkColor = DefaultDarkColor,
        string lightColor = DefaultLightColor)
    {
        Guard.NotNull(matrix, nameof(matrix));
        Guard.InRange(quietZoneModules, 0, MaximumQuietZoneModules, nameof(quietZoneModules));
        RequireHexColor(darkColor, nameof(darkColor));
        RequireHexColor(lightColor, nameof(lightColor));

        int totalSize = matrix.Size + quietZoneModules * 2;
        StringBuilder svg = new();
        svg.Append(CultureInfo.InvariantCulture, $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {totalSize} {totalSize}\" ");
        svg.Append("shape-rendering=\"crispEdges\" role=\"img\" aria-label=\"QR code\">");
        svg.Append(CultureInfo.InvariantCulture, $"<rect width=\"{totalSize}\" height=\"{totalSize}\" fill=\"{lightColor}\"/>");
        svg.Append(CultureInfo.InvariantCulture, $"<path fill=\"{darkColor}\" d=\"");

        for (int row = 0; row < matrix.Size; row++)
        {
            int column = 0;
            while (column < matrix.Size)
            {
                if (!matrix.IsDark(column, row))
                {
                    column++;
                    continue;
                }
                int runStart = column;
                while (column < matrix.Size && matrix.IsDark(column, row)) column++;
                int runLength = column - runStart;
                svg.Append(CultureInfo.InvariantCulture, $"M{runStart + quietZoneModules} {row + quietZoneModules}h{runLength}v1h-{runLength}z");
            }
        }

        svg.Append("\"/></svg>");
        return svg.ToString();
    }

    private static void RequireHexColor(string color, string parameterName)
    {
        if (color is null || !HexColorPattern().IsMatch(color))
            throw new DomainValidationException(parameterName, $"{parameterName} must be a #rgb, #rrggbb or #rrggbbaa hex color.");
    }

    [GeneratedRegex("^#(?:[0-9A-Fa-f]{3}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$", RegexOptions.CultureInvariant)]
    private static partial Regex HexColorPattern();
}
