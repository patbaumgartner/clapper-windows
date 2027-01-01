using System.Globalization;
using PatBaumgartner.Clapper.Core.Domain;

namespace PatBaumgartner.Clapper.Core.Editing;

/// <summary>Camera places in words, for the command line and for agents.</summary>
public static class CameraPlaces
{
    private const double DefaultSize = 0.25;
    private const double Margin = 0.04;

    /// <summary>
    /// Reads a corner, "center", "full", "hidden", or the middle of the circle as two shares of the
    /// picture ("0.3,0.6"). The size is a share of its shorter side.
    /// </summary>
    public static (CameraLook Look, EditRegion? Region) Parse(string place, double? size, double width, double height)
    {
        if (size is < CameraTrack.SmallestSize or > 1)
        {
            throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"The size of the camera is a share from {CameraTrack.SmallestSize} to 1."));
        }

        var name = place.Trim().Replace("-", string.Empty).ToLowerInvariant();
        if (name is "full" or "hidden")
        {
            return (name == "full" ? CameraLook.Full : CameraLook.Hidden, null);
        }

        if (width <= 0 || height <= 0)
        {
            throw new InvalidOperationException("This take has no picture yet.");
        }

        var diameter = size ?? DefaultSize;
        var shortSide = Math.Min(width, height);
        var (insetX, insetY) = ((Margin + diameter / 2) * shortSide / width, (Margin + diameter / 2) * shortSide / height);
        var (x, y) = name switch
        {
            "topleft" => (insetX, insetY),
            "topright" => (1 - insetX, insetY),
            "bottomleft" => (insetX, 1 - insetY),
            "bottomright" => (1 - insetX, 1 - insetY),
            "center" or "centre" => (0.5, 0.5),
            _ => Point(place),
        };
        return (CameraLook.Bubble, CameraMoves.Region(x, y, diameter, width, height));
    }

    public static string Describe(EditProposal edit) => edit.Camera switch
    {
        CameraLook.Full => "The camera fills the picture",
        CameraLook.Hidden => "The camera is hidden",
        _ => "The camera is at its new place",
    };

    private static (double X, double Y) Point(string text)
    {
        var parts = text.Split(',');
        return parts.Length == 2 && Share(parts[0]) is { } x && Share(parts[1]) is { } y
            ? (x, y)
            : throw new ArgumentException($"'{text}' is not a place. Use bottomRight, bottomLeft, topRight, topLeft, center, full, hidden, or two shares such as 0.3,0.6");

        static double? Share(string part) =>
            double.TryParse(part, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var value) && value <= 1 ? value : null;
    }
}
