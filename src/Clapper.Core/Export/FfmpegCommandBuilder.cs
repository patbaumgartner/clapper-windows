using System.Globalization;
using System.Text;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;

namespace PatBaumgartner.Clapper.Core.Export;

/// <summary>Everything one render needs. Paths are inputs only; building the command touches no file.</summary>
public sealed record RenderRequest
{
    /// <summary>Path to the recorded take.</summary>
    public required string InputPath { get; init; }

    /// <summary>Render plan from <see cref="TimelineCompiler.Compile"/>.</summary>
    public required IReadOnlyList<RenderSegment> Segments { get; init; }

    public required ExportProfile Profile { get; init; }

    public required string OutputPath { get; init; }

    public required int SourceWidth { get; init; }

    public required int SourceHeight { get; init; }

    /// <summary>Color matrix of the source as ffprobe names it, or null when unknown.</summary>
    public string? SourceColorSpace { get; init; }

    public bool HasAudio { get; init; }

    /// <summary>Channels of the sound, 0 when unknown.</summary>
    public int AudioChannels { get; init; }

    /// <summary>Accepted title overlays (lower thirds).</summary>
    public IReadOnlyList<EditProposal> Titles { get; init; } = [];

    public BrandKit? BrandKit { get; init; }

    /// <summary>Camera recording to show on top of the screen, or null.</summary>
    public string? CameraPath { get; init; }

    /// <summary>Accepted camera edits: where the camera is, and when it moves.</summary>
    public IReadOnlyList<EditProposal> CameraEdits { get; init; } = [];

    /// <summary>SubRip file in output time to render into the picture, or null.</summary>
    public string? BurnCaptionsPath { get; init; }

    public ExportOptions Options { get; init; } = ExportOptions.Default;

    /// <summary>
    /// True for one take of a joined video: sound stays uncompressed and a GIF gets its colors later,
    /// because both are only right when they are done once for the whole video.
    /// </summary>
    public bool IsPart { get; init; }
}

/// <summary>
/// Builds the ffmpeg command line that renders accepted edits into a final video.
/// Every render segment becomes a trimmed, retimed, blurred, zoomed and fitted slice; the slices
/// are concatenated, then camera, logo and captions go on top.
/// Keeping this as a pure function of its inputs makes the whole pipeline testable.
/// </summary>
public static class FfmpegCommandBuilder
{
    /// <summary>Arguments for probing a media file (duration, resolution, streams).</summary>
    public static IReadOnlyList<string> BuildProbeArguments(string mediaPath) =>
    [
        "-v", "error",
        "-print_format", "json",
        "-show_format",
        "-show_streams",
        mediaPath,
    ];

    /// <summary>Builds the full ffmpeg argument list for exporting.</summary>
    public static IReadOnlyList<string> BuildExportArguments(RenderRequest request)
    {
        if (request.Segments.Count == 0)
        {
            throw new ArgumentException("A render plan needs at least one segment.", nameof(request));
        }

        var hasAudio = request.HasAudio && !request.Profile.IsGif;
        var logoPath = request.BrandKit?.LogoPath;

        var arguments = new List<string> { "-y", "-i", request.InputPath };
        var inputCount = 1;
        var cameraInput = AddInput(request.CameraPath);
        var logoInput = AddInput(logoPath);

        var filters = new List<string>();
        AddSegments(filters, request, hasAudio);

        var video = "[joined]";
        if (cameraInput is { } camera)
        {
            video = AddCamera(filters, request, camera, video);
        }

        if (logoInput is { } logo)
        {
            video = AddLogo(filters, request, logo, video);
        }

        if (request.BurnCaptionsPath is { } captions)
        {
            filters.Add($"{video}subtitles=filename={EscapeFilterValue(captions)}:force_style={EscapeFilterValue(CaptionStyle(request))}[captioned]");
            video = "[captioned]";
        }

        var writesGif = request.Profile.IsGif && !request.IsPart;
        filters.Add(writesGif
            ? $"{video}{GifPalette}[vout]"
            : $"{video}{(IsWideGamut(request) ? "null" : TagBt709)}[vout]");

        if (hasAudio)
        {
            filters.Add($"[ajoined]{(request.Options.CleanVoice ? VoiceCleanup : "anull")}[aout]");
        }

        arguments.AddRange(["-filter_complex", string.Join(';', filters), "-map", "[vout]"]);
        if (hasAudio)
        {
            arguments.AddRange(["-map", "[aout]"]);
        }

        if (writesGif)
        {
            arguments.AddRange(["-loop", "0", request.OutputPath]);
            return arguments;
        }

        arguments.AddRange(["-c:v", "libx264", "-preset", "medium", "-crf", request.Profile.IsGif ? "8" : "20", "-pix_fmt", "yuv420p"]);
        if (hasAudio)
        {
            arguments.AddRange(request.IsPart ? ["-c:a", "pcm_s16le"] : SoundCodec(request.AudioChannels));
        }

        arguments.AddRange(["-movflags", "+faststart", request.OutputPath]);
        return arguments;

        int? AddInput(string? path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return null;
            }

            arguments.AddRange(["-i", path]);
            return inputCount++;
        }
    }

    /// <summary>
    /// One channel needs less than two. It must also get less: at 192k the AAC encoder of ffmpeg 9
    /// never finishes some mono sounds, such as a short beep after silence.
    /// </summary>
    internal static IReadOnlyList<string> SoundCodec(int channels) => ["-c:a", "aac", "-b:a", channels == 1 ? "128k" : "192k"];

    /// <summary>Colors picked for this video instead of a fixed set.</summary>
    internal const string GifPalette =
        "split[gif][forpalette];[forpalette]palettegen=stats_mode=diff[palette];[gif][palette]paletteuse=dither=bayer:bayer_scale=3";

    /// <summary>Rumble and hiss out, then level to -16 LUFS. loudnorm works at 192 kHz, so the rate is set back.</summary>
    private const string VoiceCleanup = "highpass=f=80,afftdn=nr=12:nf=-40,loudnorm=I=-16:LRA=11:TP=-1.5,aresample=48000";

    /// <summary>HD video is BT.709 everywhere on the web. Saying so keeps players from guessing.</summary>
    private const string TagBt709 = "setparams=range=tv:colorspace=bt709:color_primaries=bt709:color_trc=bt709";

    /// <summary>Recordings from the graphics card's encoder are BT.601; the finished video should not be.</summary>
    private static string ToBt709(RenderRequest request) =>
        request.SourceColorSpace is "smpte170m" or "bt470bg" ? ",scale=in_color_matrix=bt601:out_color_matrix=bt709" : string.Empty;

    private static bool IsWideGamut(RenderRequest request) =>
        request.SourceColorSpace?.StartsWith("bt2020", StringComparison.Ordinal) == true;

    private static void AddSegments(List<string> filters, RenderRequest request, bool hasAudio)
    {
        // concat consumes its inputs interleaved per segment: video first, then audio.
        var concatInputs = new List<string>();

        for (var i = 0; i < request.Segments.Count; i++)
        {
            var segment = request.Segments[i];
            var index = Int(i);

            filters.Add($"[0:v]{TrimVideo(segment, request.Profile.Framerate)}{ToBt709(request)}[t{index}]");
            var video = $"[t{index}]";

            foreach (var blur in segment.Blurs ?? [])
            {
                video = AddBlur(filters, blur, request, video);
            }

            if (segment.Zoom is { } zoom)
            {
                var zoomed = $"[z{index}]";
                filters.Add($"{video}{ZoomFilter(zoom, segment, request)}{zoomed}");
                video = zoomed;
            }

            var fitted = $"[v{index}]";
            filters.Add(FitFilter(request, video, fitted, index));
            concatInputs.Add(AddTitles(filters, request, segment, fitted, index));

            if (hasAudio)
            {
                filters.Add($"[0:a]{TrimAudio(segment)}[a{index}]");
                concatInputs.Add($"[a{index}]");
            }
        }

        filters.Add(string.Concat(concatInputs)
            + $"concat=n={Int(request.Segments.Count)}:v=1:a={(hasAudio ? "1[joined][ajoined]" : "0[joined]")}");
    }

    private static string TrimVideo(RenderSegment segment, int framerate) =>
        $"trim=start={Fmt(segment.SourceStart)}:end={Fmt(segment.SourceEnd)},setpts=(PTS-STARTPTS)"
        + (IsRetimed(segment) ? $"/{Fmt(segment.Speed)}" : string.Empty)
        + $",fps={Int(framerate)}";

    private static string TrimAudio(RenderSegment segment) =>
        $"atrim=start={Fmt(segment.SourceStart)}:end={Fmt(segment.SourceEnd)},asetpts=PTS-STARTPTS"
        + (IsRetimed(segment) ? Tempo(segment.Speed) : string.Empty);

    private static bool IsRetimed(RenderSegment segment) => Math.Abs(segment.Speed - 1.0) > 0.0001;

    /// <summary>atempo goes no slower than half speed, so slower playback chains two of them.</summary>
    private static string Tempo(double speed) =>
        speed < 0.5 ? $",atempo=0.5,atempo={Fmt(speed / 0.5)}" : $",atempo={Fmt(speed)}";

    /// <summary>
    /// Hides a region by shrinking it to a handful of pixels and stretching it back. Unlike a blur
    /// radius this works at any region size, and the detail is gone rather than smeared.
    /// </summary>
    private static string AddBlur(List<string> filters, EditRegion region, RenderRequest request, string video) =>
        AddBlur(filters, region, request.SourceWidth, request.SourceHeight, video);

    private static string AddBlur(List<string> filters, EditRegion region, int sourceWidth, int sourceHeight, string video)
    {
        var (x, y, width, height) = PixelRegion(region, sourceWidth, sourceHeight);
        var id = Int(filters.Count);
        var smallWidth = Int(Math.Max(2, width / 24));
        var smallHeight = Int(Math.Max(1, height / 24));

        filters.Add($"{video}split[keep{id}][hide{id}]");
        filters.Add($"[hide{id}]crop={Int(width)}:{Int(height)}:{Int(x)}:{Int(y)},"
            + $"scale={smallWidth}:{smallHeight}:flags=area,scale={Int(width)}:{Int(height)}:flags=bilinear[hidden{id}]");
        filters.Add($"[keep{id}][hidden{id}]overlay={Int(x)}:{Int(y)}[blur{id}]");
        return $"[blur{id}]";
    }

    /// <summary>One picture for a page: hidden areas are gone, and it is no wider than asked for.</summary>
    internal static string PictureFilter(int width, IReadOnlyList<EditRegion> hidden, int sourceWidth, int sourceHeight)
    {
        var filters = new List<string>();
        var video = hidden.Aggregate("[0:v]", (current, region) => AddBlur(filters, region, sourceWidth, sourceHeight, current));
        filters.Add($"{video}scale='min({Int(width)},iw)':-2:flags=lanczos[out]");
        return string.Join(';', filters);
    }

    /// <summary>
    /// Moves the picture smoothly onto the region and back out. The formula is
    /// <see cref="ZoomWindow.ProgressAt"/> in ffmpeg's language; the app previews with that one.
    /// </summary>
    private static string ZoomFilter(ZoomWindow zoom, RenderSegment segment, RenderRequest request)
    {
        // "it" is seconds into this slice of the output; now is the matching moment in the take.
        var now = $"({Fmt(segment.SourceStart)}+it*{Fmt(segment.Speed)})";
        var linear = $"clip(min({now}-{Fmt(zoom.Start)},{Fmt(zoom.End)}-{now})/{Fmt(zoom.Ease(segment.Speed))},0,1)";
        var progress = $"(st(0,{linear})*0+ld(0)*ld(0)*(3-2*ld(0)))";

        var (width, height) = FitSize(request);

        // zoompan moves in whole pixels; working on a doubled picture halves the visible stepping.
        return $"scale=2*iw:2*ih:flags=bicubic,zoompan=z='1+{Fmt(zoom.Strength - 1)}*{progress}'"
            + $":x='clip((0.5+{Fmt(zoom.CenterX - 0.5)}*{progress})*iw-iw/zoom/2,0,iw-iw/zoom)'"
            + $":y='clip((0.5+{Fmt(zoom.CenterY - 0.5)}*{progress})*ih-ih/zoom/2,0,ih-ih/zoom)'"
            + $":d=1:s={Int(width)}x{Int(height)}:fps={Int(request.Profile.Framerate)}";
    }

    /// <summary>Fits the picture into the target frame and fills what is left over.</summary>
    private static string FitFilter(RenderRequest request, string input, string output, string index)
    {
        var width = Int(request.Profile.Width);
        var height = Int(request.Profile.Height);
        var fit = $"scale={width}:{height}:force_original_aspect_ratio=decrease:flags=lanczos";

        if (request.Options.Background == FrameBackground.Solid || FitSize(request) == (request.Profile.Width, request.Profile.Height))
        {
            return $"{input}{fit},pad={width}:{height}:(ow-iw)/2:(oh-ih)/2:color={BrandColor(request.BrandKit)},setsar=1{output}";
        }

        var small = $"{Int(request.Profile.Width / 8)}:{Int(request.Profile.Height / 8)}";
        return $"{input}split[bg{index}][fg{index}];"
            + $"[bg{index}]scale={small}:force_original_aspect_ratio=increase,crop={small},gblur=sigma=8,eq=brightness=-0.12,scale={width}:{height},setsar=1[soft{index}];"
            + $"[fg{index}]{fit},setsar=1[sharp{index}];"
            + $"[soft{index}][sharp{index}]overlay=(W-w)/2:(H-h)/2{output}";
    }

    /// <summary>The size of the source once it fits the profile, in even pixels.</summary>
    private static (int Width, int Height) FitSize(RenderRequest request)
    {
        var scale = Math.Min(
            (double)request.Profile.Width / request.SourceWidth,
            (double)request.Profile.Height / request.SourceHeight);
        return (
            Math.Min(request.Profile.Width, Even(request.SourceWidth * scale)),
            Math.Min(request.Profile.Height, Even(request.SourceHeight * scale)));
    }

    /// <summary>Lower thirds: each title reads the previous filter's output and draws on top of it.</summary>
    private static string AddTitles(List<string> filters, RenderRequest request, RenderSegment segment, string video, string index)
    {
        var number = 0;
        foreach (var title in request.Titles)
        {
            if (BuildTitleFilter(title, segment, request.Profile, request.BrandKit) is not { } overlay)
            {
                continue;
            }

            var output = $"[vt{index}_{number++:00}]";
            filters.Add($"{video}{overlay}{output}");
            video = output;
        }

        return video;
    }

    /// <summary>
    /// The camera on top of the screen, following the same cuts and speed-ups: a round picture that
    /// stands where <see cref="CameraTrack"/> says and glides when that changes, and the whole frame
    /// where the user wants to be seen in full.
    /// </summary>
    private static string AddCamera(List<string> filters, RenderRequest request, int input, string video)
    {
        var (width, height) = (request.Profile.Width, request.Profile.Height);
        var track = CameraTrack.Compile(
            request.CameraEdits, request.Segments, HomeOf(request.Options.Camera, width, height),
            (request.SourceWidth, request.SourceHeight), (width, height));

        var inputs = new List<string>();
        for (var i = 0; i < request.Segments.Count; i++)
        {
            // tpad: a camera that stopped early freezes on its last picture instead of shifting everything after it.
            filters.Add($"[{Int(input)}:v]tpad=stop=-1:stop_mode=clone,{TrimVideo(request.Segments[i], request.Profile.Framerate)}[c{Int(i)}]");
            inputs.Add($"[c{Int(i)}]");
        }

        var hasFull = track.Full.Count > 0;
        filters.Add($"{string.Concat(inputs)}concat=n={Int(inputs.Count)}:v=1:a=0{(hasFull ? ",split[person][fullperson]" : "[person]")}");
        video = AddRoundCamera(filters, request, track, "[person]", video);
        return hasFull ? AddFullCamera(filters, request, track, "[fullperson]", video) : video;
    }

    /// <summary>The corner the export options name, in pixels of the frame.</summary>
    public static CameraCircle HomeOf(CameraPosition position, double width, double height) => CameraTrack.Corner(
        right: position is not (CameraPosition.TopLeft or CameraPosition.BottomLeft),
        bottom: position is not (CameraPosition.TopLeft or CameraPosition.TopRight),
        width, height);

    /// <summary>
    /// Drawn once at its largest and scaled down where it is smaller. The masks are computed once and
    /// repeated, so the picture costs next to nothing per frame while it stands still.
    /// </summary>
    private static string AddRoundCamera(List<string> filters, RenderRequest request, CameraTrack track, string person, string video)
    {
        var size = Even(track.Stops.Max(s => s.Circle.Size));
        if (size < 2)
        {
            filters.Add($"{person}nullsink");
            return video;
        }

        var framerate = request.Profile.Framerate;
        var ring = Math.Max(2, Even(size * 0.02));
        filters.Add($"{person}crop='min(iw,ih)':'min(iw,ih)',scale={Int(size)}:{Int(size)}:flags=lanczos,setsar=1[face]");
        filters.Add($"color=c={HexColor(request.BrandKit?.AccentColor) ?? "white"}:s={Int(size)}x{Int(size)}:r={Int(framerate)}:d=0.1,trim=end_frame=1[ringcolor]");
        filters.Add($"{RingMask(size, ring, framerate)}[ringmask]");
        filters.Add("[ringcolor][ringmask]alphamerge[ring]");
        filters.Add("[face][ring]overlay=0:0[ringed]");
        filters.Add($"{CircleMask(size, framerate)},loop=loop=-1:size=1[mask]");

        if (track.Stops.Count == 1)
        {
            var (centerX, centerY, _) = track.Stops[0].Circle;
            filters.Add("[ringed][mask]alphamerge[bubble]");
            filters.Add($"{video}[bubble]overlay={Int(Even(centerX - size / 2.0))}:{Int(Even(centerY - size / 2.0))}:shortest=1[withcamera]");
            return "[withcamera]";
        }

        var diameter = Path(track, c => c.Size);
        var changesSize = track.Stops.Any(s => Math.Abs(s.Circle.Size - track.Stops[0].Circle.Size) > 0.5);
        filters.Add(changesSize
            ? $"[ringed][mask]alphamerge,scale=w='max(2,2*round({diameter}/2))':h='max(2,2*round({diameter}/2))':eval=frame:flags=bicubic[bubble]"
            : "[ringed][mask]alphamerge[bubble]");
        filters.Add($"{video}[bubble]overlay=x='{Path(track, c => c.CenterX)}-w/2':y='{Path(track, c => c.CenterY)}-h/2':shortest=1"
            + $"{(changesSize ? $":enable='gt({diameter},4)'" : string.Empty)}[withcamera]");
        return "[withcamera]";
    }

    private static string AddFullCamera(List<string> filters, RenderRequest request, CameraTrack track, string person, string video)
    {
        var size = $"{Int(request.Profile.Width)}:{Int(request.Profile.Height)}";
        var fades = new StringBuilder();
        foreach (var (start, end, fadeIn, fadeOut) in track.Full)
        {
            // Each fade only sees its own moment; otherwise the first one to end would hide all that follows.
            fades.Append(fadeIn > 0 ? Fade("in", start, fadeIn) : string.Empty);
            fades.Append(fadeOut > 0 ? Fade("out", end - fadeOut, fadeOut) : string.Empty);
        }

        var visible = string.Join('+', track.Full.Select(f => $"between(t,{Fmt(f.Start)},{Fmt(f.End)})"));
        filters.Add($"{person}scale={size}:force_original_aspect_ratio=increase:flags=bicubic,crop={size},setsar=1,format=yuva420p{fades}[fullcamera]");
        filters.Add($"{video}[fullcamera]overlay=0:0:shortest=1:enable='{visible}'[withfullcamera]");
        return "[withfullcamera]";

        static string Fade(string direction, double start, double length) =>
            $",fade=t={direction}:st={Fmt(start)}:d={Fmt(length)}:alpha=1:enable='between(t,{Fmt(start)},{Fmt(start + length)})'";
    }

    /// <summary>
    /// One number of the camera's way as an ffmpeg expression of t, the same as
    /// <see cref="CameraTrack.CircleAt"/>. The stops are searched by halves, which keeps the
    /// expression shallow enough for ffmpeg even with hundreds of moves.
    /// </summary>
    private static string Path(CameraTrack track, Func<CameraCircle, double> value)
    {
        return Between(0, track.Stops.Count - 1);

        string Between(int first, int last)
        {
            if (first == last)
            {
                return At(first);
            }

            var middle = (first + last + 1) / 2;
            return $"if(lt(t,{Fmt(track.Stops[middle].Start)}),{Between(first, middle - 1)},{Between(middle, last)})";
        }

        string At(int index)
        {
            var stop = track.Stops[index];
            var to = value(stop.Circle);
            var from = index == 0 ? to : value(track.Stops[index - 1].Circle);
            return stop.Ease <= 0 || Math.Abs(to - from) < 0.01
                ? Fmt(to)
                : $"({Fmt(from)}+({Fmt(to - from)})*(st(0,clip((t-{Fmt(stop.Start)})/{Fmt(stop.Ease)},0,1))*0+ld(0)*ld(0)*(3-2*ld(0))))";
        }
    }

    /// <summary>One frame holding a white, soft-edged ring on black, along the edge of the circle.</summary>
    private static string RingMask(int size, int ring, int framerate) =>
        $"color=c=black:s={Int(size)}x{Int(size)}:r={Int(framerate)}:d=0.1,trim=end_frame=1,format=gray,"
        + $"geq=lum='255*clip(hypot(X-W/2+0.5,Y-H/2+0.5)-W/2+{Int(ring)},0,1)'";

    /// <summary>One frame holding a white, soft-edged circle on black.</summary>
    private static string CircleMask(int size, int framerate) =>
        $"color=c=black:s={Int(size)}x{Int(size)}:r={Int(framerate)}:d=0.1,trim=end_frame=1,format=gray,"
        + "geq=lum='255*clip(W/2-hypot(X-W/2+0.5,Y-H/2+0.5),0,1)'";

    private static string AddLogo(List<string> filters, RenderRequest request, int input, string video)
    {
        var shortSide = Math.Min(request.Profile.Width, request.Profile.Height);
        var height = Even(shortSide * 0.07);
        var margin = Even(shortSide * 0.04);
        filters.Add($"[{Int(input)}:v]scale=-1:{Int(height)}:flags=lanczos,format=rgba,colorchannelmixer=aa=0.9[logo]");
        filters.Add($"{video}[logo]overlay=W-w-{Int(margin)}:{Int(margin)}[withlogo]");
        return "[withlogo]";
    }

    /// <summary>Captions in libass style: white on a translucent box, clear of the camera bubble and the progress bar.</summary>
    private static string CaptionStyle(RenderRequest request)
    {
        // libass scales SubRip styles from a virtual 288 pixel high screen.
        var portrait = request.Profile.Height > request.Profile.Width;
        var fontName = request.BrandKit?.FontFamily ?? (OperatingSystem.IsWindows() ? "Segoe UI Semibold" : "DejaVu Sans");
        return $"FontName={fontName.Replace(",", string.Empty)},FontSize={(portrait ? 9 : 15)},PrimaryColour=&H00FFFFFF,"
            + $"BackColour=&H70000000,OutlineColour=&H70000000,BorderStyle=4,Outline=0,Shadow=4,Alignment=2,MarginV={(portrait ? 60 : 18)}";
    }

    /// <summary>
    /// Arguments that embed a chapter file into an already-rendered MP4 without re-encoding
    /// (stream copy). Verified against ffmpeg 9: the result reports the chapters via ffprobe.
    ///
    /// Note: the MP4 muxer stores chapters in a small <c>bin_data</c> metadata track (that is how
    /// the QuickTime chapter spec works). Players and YouTube ignore the track for playback and
    /// read the chapters from it — this is expected, not corruption.
    /// </summary>
    public static IReadOnlyList<string> BuildChapterMuxArguments(string videoPath, string chaptersPath, string outputPath) =>
    [
        "-y",
        "-i", videoPath,
        "-i", chaptersPath,
        "-map_metadata", "1",
        "-map_chapters", "1",
        "-codec", "copy",
        outputPath,
    ];

    /// <summary>Converts a normalized region to even pixel coordinates for ffmpeg's crop filter.</summary>
    internal static (int X, int Y, int Width, int Height) PixelRegion(EditRegion region, int sourceWidth, int sourceHeight)
    {
        var clamped = region.Clamped();
        var x = Even(clamped.X * sourceWidth);
        var y = Even(clamped.Y * sourceHeight);
        var w = Even(clamped.Width * sourceWidth);
        var h = Even(clamped.Height * sourceHeight);

        // Keep the region inside the frame, with at least a 2px crop box.
        x = Math.Clamp(x, 0, Math.Max(0, sourceWidth - 2));
        y = Math.Clamp(y, 0, Math.Max(0, sourceHeight - 2));
        w = Math.Min(w, sourceWidth - x);
        h = Math.Min(h, sourceHeight - y);
        return (x, y, Math.Max(2, w), Math.Max(2, h));
    }

    /// <summary>
    /// Builds one drawtext lower-third filter for a title whose window overlaps <paramref name="segment"/>,
    /// or null when the title does not meaningfully overlap it. The title's source-time window is mapped
    /// into the segment's output time (cuts remove footage, speed-ups compress it).
    /// </summary>
    internal static string? BuildTitleFilter(EditProposal title, RenderSegment segment, ExportProfile profile, BrandKit? brandKit)
    {
        if (title.Kind != EditKind.Title || string.IsNullOrWhiteSpace(title.Text))
        {
            return null;
        }

        var localStart = Math.Max(0, (title.Start - segment.SourceStart) / segment.Speed);
        var localEnd = Math.Min(segment.OutputDuration, (title.End - segment.SourceStart) / segment.Speed);
        if (localEnd - localStart < 0.05)
        {
            return null;
        }

        var text = ChapterFile.SanitizeTitle(title.Text);
        var fontSize = TitleFontSize(text, profile);
        var margin = Math.Max(12, profile.Height / 14);

        return $"drawtext={TitleFont(brandKit, text)}"
            + $"text={EscapeFilterValue(text)}:expansion=none"
            + $":fontsize={Int(fontSize)}:fontcolor=white:box=1"
            + $":boxcolor={BrandColor(brandKit)}@0.55:boxborderw={Int(Math.Max(6, fontSize / 3))}"
            + $":x=(w-text_w)/2:y=h-th-{Int(margin)}"
            + $":enable='between(t,{Fmt(localStart)},{Fmt(localEnd)})'";
    }

    /// <summary>Large enough to read on a phone, small enough that a long title stays inside the frame.</summary>
    private static int TitleFontSize(string text, ExportProfile profile)
    {
        const double averageGlyphWidth = 0.58;
        var preferred = Math.Min(profile.Width, profile.Height) / 18;
        var widest = (int)(profile.Width * 0.86 / (Math.Max(1, Writing.Width(text)) * averageGlyphWidth));
        return Math.Max(12, Math.Min(preferred, widest));
    }

    private static string TitleFont(BrandKit? brandKit, string text)
    {
        if (!string.IsNullOrWhiteSpace(brandKit?.FontFamily))
        {
            return $"font={EscapeFilterValue(brandKit.FontFamily)}:";
        }

        return ResolveTitleFont(text) is { } file ? $"fontfile={EscapeFilterValue(file)}:" : string.Empty;
    }

    /// <summary>The brand's primary color as an ffmpeg color literal ("0xRRGGBB"), or black without a valid one.</summary>
    internal static string BrandColor(BrandKit? brandKit) => HexColor(brandKit?.PrimaryColor) ?? "black";

    private static string? HexColor(string? hex) =>
        BrandKit.IsHexColor(hex) ? "0x" + hex![1..].ToUpperInvariant() : null;

    /// <summary>
    /// Escapes free text or a path for use as a filter option. ffmpeg unescapes twice: the filter
    /// graph first, the option list second, so characters special to either are escaped for both.
    /// </summary>
    internal static string EscapeFilterValue(string value)
    {
        var option = EscapeEach(value, "\\':");
        return EscapeEach(option, "\\'[],;");

        static string EscapeEach(string text, string special) =>
            string.Concat(text.Select(c => special.Contains(c) ? $"\\{c}" : c.ToString()));
    }

    /// <summary>
    /// A bold system font for titles, resolved at build time. When nothing is found, drawtext falls
    /// back to its own default (fontconfig), which is fine on most builds.
    /// </summary>
    internal static string? ResolveTitleFont(string text = "")
    {
        foreach (var candidate in (string[])
        [
            .. FontsFor(text),
            @"C:\Windows\Fonts\segoeuib.ttf", // Segoe UI Bold — every Windows 10/11 install
            @"C:\Windows\Fonts\arialbd.ttf",  // Arial Bold fallback
            "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf", // Ubuntu CI
            "/usr/share/fonts/TTF/DejaVuSans-Bold.ttf",             // Arch
            "/System/Library/Fonts/Supplemental/Arial Bold.ttf",    // macOS dev machines
        ])
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>drawtext uses one font for everything, so the title needs one that has its letters.</summary>
    private static string[] FontsFor(string text)
    {
        bool Has(char from, char to) => text.Any(c => c >= from && c <= to);
        const string windows = @"C:\Windows\Fonts\";
        const string noto = "/usr/share/fonts/opentype/noto/NotoSansCJK-Bold.ttc";
        return true switch
        {
            _ when Has('\u3040', '\u30FF') => [windows + "YuGothB.ttc", windows + "meiryob.ttc", windows + "msgothic.ttc", noto, "/System/Library/Fonts/ヒラギノ角ゴシック W6.ttc"],
            _ when Has('\uAC00', '\uD7A3') => [windows + "malgunbd.ttf", noto, "/System/Library/Fonts/AppleSDGothicNeo.ttc"],
            _ when Has('\u3400', '\u9FFF') => [windows + "msyhbd.ttc", windows + "YuGothB.ttc", noto, "/System/Library/Fonts/PingFang.ttc", "/System/Library/Fonts/STHeiti Medium.ttc"],
            _ when Has('\u0E00', '\u0EFF') => [windows + "LeelaUIb.ttf", "/usr/share/fonts/truetype/noto/NotoSansThai-Bold.ttf", "/System/Library/Fonts/Supplemental/Thonburi.ttc"],
            _ when Has('\u0900', '\u0DFF') => [windows + "NirmalaB.ttf", windows + "Nirmala.ttc", windows + "Nirmala.ttf", "/usr/share/fonts/truetype/noto/NotoSansDevanagari-Bold.ttf", "/System/Library/Fonts/Kohinoor.ttc"],
            _ => [],
        };
    }

    private static int Even(double value)
    {
        var rounded = (int)Math.Round(value, MidpointRounding.AwayFromZero);
        return rounded % 2 == 0 ? rounded : rounded + 1;
    }

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Fmt(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
