using PatBaumgartner.Clapper.Core.Domain;

namespace PatBaumgartner.Clapper.Core.Editing;

/// <summary>Turns "from here on I stand there" into edits. Pure; the app and the command line apply the result.</summary>
public static class CameraMoves
{
    /// <summary>This close to where a placement begins, placing again corrects it instead of adding a move.</summary>
    public const double SameMoment = 1;

    private const double Shortest = 0.1;

    /// <summary>The placement in effect at a moment of the take, or null for the corner the export picks. The latest to begin wins.</summary>
    public static EditProposal? At(IEnumerable<EditProposal> edits, string takeId, double time) =>
        edits.Where(e => IsPlacement(e, takeId) && time >= e.Start && time < e.End).MaxBy(e => e.Start);

    /// <summary>
    /// Places the camera from a moment on. It stays until the next placement, or the end of the one it
    /// takes over from. With <paramref name="until"/> it holds for exactly that range.
    /// </summary>
    public static EditChange Place(
        IReadOnlyList<EditProposal> edits, string takeId, double duration, double at, CameraLook look, EditRegion? region, double? until = null)
    {
        at = Math.Clamp(at < SameMoment / 2 ? 0 : at, 0, Math.Max(0, duration - Shortest));
        region = look == CameraLook.Bubble ? region?.Clamped() : null;
        if (until is { } end)
        {
            return new EditChange([New(at, Math.Min(end, duration))], []);
        }

        if (At(edits, takeId, at) is { } current)
        {
            return at - current.Start < SameMoment
                ? new EditChange([current with { Camera = look, Region = region }], [])
                : new EditChange([current with { End = Math.Round(at, 2) }, New(at, current.End)], []);
        }

        var next = edits.Where(e => IsPlacement(e, takeId) && e.Start > at).Select(e => (double?)e.Start).Min() ?? duration;
        return new EditChange([New(at, next)], []);

        EditProposal New(double from, double to) =>
            to - from < Shortest
                ? throw new InvalidOperationException("This is too short for the camera to move.")
                : EditChange.ByUser(takeId, EditKind.Camera, from, to) with { Camera = look, Region = region };
    }

    /// <summary>The box around a round camera, from its middle and its size as a share of the shorter side of the picture.</summary>
    public static EditRegion Region(double centerX, double centerY, double size, double width, double height)
    {
        var diameter = Math.Clamp(size, CameraTrack.SmallestSize, 1) * Math.Min(width, height);
        var (w, h) = (diameter / width, diameter / height);
        return new EditRegion(Math.Clamp(centerX - w / 2, 0, 1 - w), Math.Clamp(centerY - h / 2, 0, 1 - h), w, h);
    }

    private static bool IsPlacement(EditProposal edit, string takeId) =>
        edit is { Kind: EditKind.Camera, Status: EditStatus.Accepted } && edit.TakeId == takeId;
}
