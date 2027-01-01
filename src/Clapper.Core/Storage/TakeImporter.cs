using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Export;

namespace PatBaumgartner.Clapper.Core.Storage;

/// <summary>Turns an existing video (OBS, Game Bar, a phone) into a take.</summary>
public static class TakeImporter
{
    /// <summary>Copies the video, and optionally a camera recording, into a new take. The originals stay where they are.</summary>
    public static TakeMeta Import(
        ProjectStore store, FfmpegExporter exporter, string projectId, string videoPath, string? title = null, string? cameraPath = null)
    {
        foreach (var path in new[] { videoPath, cameraPath })
        {
            if (path is not null && !File.Exists(path))
            {
                throw new InvalidOperationException($"File not found: {path}");
            }
        }

        // Probed before anything is copied: a file that is not a video must not leave an empty take behind.
        var video = exporter.Probe(videoPath);
        if (video.Width == 0)
        {
            throw new InvalidOperationException($"'{Path.GetFileName(videoPath)}' has no picture.");
        }

        var take = store.CreateTake(projectId, string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(videoPath) : title.Trim());
        try
        {
            take.ApplyVideo(CopyInto(videoPath, "video"), video);
            take.CameraFile = cameraPath is null ? null : CopyInto(cameraPath, "camera");
            store.SaveTake(projectId, take);
            return take;
        }
        catch
        {
            store.DeleteTake(projectId, take.Id);
            throw;
        }

        string CopyInto(string source, string name)
        {
            var fileName = name + Path.GetExtension(source).ToLowerInvariant();
            File.Copy(source, Path.Combine(store.TakeDirectory(projectId, take.Id), fileName), overwrite: true);
            return fileName;
        }
    }
}
