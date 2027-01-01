using System.Text;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;
using PatBaumgartner.Clapper.Core.Logging;

namespace PatBaumgartner.Clapper.Core.Storage;

/// <summary>
/// The project store: everything Clapper knows lives as plain files under one root directory.
/// No database, no cloud. A project folder can be copied, zipped, or opened by any agent.
///
/// Layout:
///   &lt;root&gt;/projects/&lt;projectId&gt;/project.json
///                                /takes/&lt;takeId&gt;/meta.json, video.mp4, transcript.json, events.jsonl
///                                /edits/proposals/&lt;editId&gt;.json
///                                /edits/plan.json          (the accepted edits, the render truth)
///                                /exports/
///                                /brandkits/&lt;brandKitId&gt;.json
/// </summary>
public sealed class ProjectStore
{
    private readonly TimeProvider _time;
    private int _idCounter;

    public ProjectStore(string rootDirectory, TimeProvider? time = null)
    {
        RootDirectory = Path.GetFullPath(rootDirectory);
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// Builds a unique id: timestamp plus a per-store counter, so two entities created in the
    /// same millisecond never collide.
    /// </summary>
    private string NextId(string prefix)
    {
        var sequence = Interlocked.Increment(ref _idCounter);
        return $"{prefix}-{_time.GetUtcNow():yyyyMMdd-HHmmssfff}-{sequence:000}";
    }

    /// <summary>Absolute path of the store root.</summary>
    public string RootDirectory { get; }

    public string ProjectsDirectory => Path.Combine(RootDirectory, "projects");

    public string ProjectDirectory(string projectId) => Path.Combine(ProjectsDirectory, SafeId(projectId));

    public string ProjectFilePath(string projectId) => Path.Combine(ProjectDirectory(projectId), "project.json");

    public string TakesDirectory(string projectId) => Path.Combine(ProjectDirectory(projectId), "takes");

    public string TakeDirectory(string projectId, string takeId) => Path.Combine(TakesDirectory(projectId), SafeId(takeId));

    public string TakeMetaPath(string projectId, string takeId) => Path.Combine(TakeDirectory(projectId, takeId), "meta.json");

    public string TranscriptPath(string projectId, string takeId) => Path.Combine(TakeDirectory(projectId, takeId), "transcript.json");

    public string EventsPath(string projectId, string takeId) => Path.Combine(TakeDirectory(projectId, takeId), "events.jsonl");

    public string ProposalsDirectory(string projectId) => Path.Combine(ProjectDirectory(projectId), "edits", "proposals");

    public string PlanPath(string projectId) => Path.Combine(ProjectDirectory(projectId), "edits", "plan.json");

    public string ExportsDirectory(string projectId) => Path.Combine(ProjectDirectory(projectId), "exports");

    public string BrandKitsDirectory(string projectId) => Path.Combine(ProjectDirectory(projectId), "brandkits");

    /// <summary>Where the shell hooks and the VS Code extension drop events until they are ingested.</summary>
    public static string StagingFilePath
    {
        get
        {
            var directory = Environment.GetEnvironmentVariable("CLAPPER_STAGING_DIR");
            if (string.IsNullOrEmpty(directory))
            {
                directory = OperatingSystem.IsWindows()
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Clapper", "staging")
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".clapper", "staging");
            }

            return Path.Combine(directory, "clapper-events.jsonl");
        }
    }

    /// <summary>
    /// The store every surface opens unless told otherwise: <c>CLAPPER_ROOT</c>, or a Clapper folder
    /// in the user's videos, because that is where recordings belong.
    /// </summary>
    public static string DefaultRoot
    {
        get
        {
            var root = Environment.GetEnvironmentVariable("CLAPPER_ROOT");
            if (!string.IsNullOrEmpty(root))
            {
                return root;
            }

            var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            return Path.Combine(
                string.IsNullOrEmpty(videos) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : videos,
                "Clapper");
        }
    }

    // ---------------------------------------------------------------- projects

    /// <summary>Creates a new empty project and writes its project.json.</summary>
    public Project CreateProject(string name)
    {
        var now = _time.GetUtcNow();
        var project = new Project
        {
            Id = $"{NextId("prj")}-{Slug(name)}",
            Name = name,
            CreatedAt = now,
            UpdatedAt = now,
        };

        Directory.CreateDirectory(ProjectDirectory(project.Id));
        SaveProject(project);
        return project;
    }

    /// <summary>Loads a project, or returns null when the id is unknown.</summary>
    public Project? LoadProject(string projectId)
    {
        var path = ProjectFilePath(projectId);
        return File.Exists(path) ? Project.FromJson(File.ReadAllText(path)) : null;
    }

    /// <summary>Persists a project, stamping UpdatedAt.</summary>
    public void SaveProject(Project project)
    {
        project.UpdatedAt = _time.GetUtcNow();
        Directory.CreateDirectory(ProjectDirectory(project.Id));
        WriteAtomic(ProjectFilePath(project.Id), project.ToJson());
    }

    /// <summary>Lists every project in the store, newest first.</summary>
    public IReadOnlyList<ProjectSummary> ListProjects()
    {
        if (!Directory.Exists(ProjectsDirectory))
        {
            return [];
        }

        var summaries = new List<ProjectSummary>();
        foreach (var directory in Directory.EnumerateDirectories(ProjectsDirectory))
        {
            var project = ReadOrSkip(() => LoadProject(Path.GetFileName(directory)));
            if (project is null)
            {
                continue;
            }

            var takeCount = Directory.Exists(TakesDirectory(project.Id))
                ? Directory.EnumerateDirectories(TakesDirectory(project.Id)).Count()
                : 0;

            summaries.Add(new ProjectSummary(project.Id, project.Name, project.CreatedAt, project.UpdatedAt, takeCount));
        }

        return [.. summaries.OrderByDescending(s => s.UpdatedAt)];
    }

    /// <summary>Deletes a project folder. There is no undo; the caller confirms first.</summary>
    public void DeleteProject(string projectId)
    {
        var directory = ProjectDirectory(projectId);
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // ---------------------------------------------------------------- takes

    /// <summary>Creates a take directory with its meta.json and returns the metadata.</summary>
    public TakeMeta CreateTake(string projectId, string title)
    {
        var now = _time.GetUtcNow();
        var take = new TakeMeta
        {
            Id = NextId("take"),
            Title = title,
            StartedAt = now,
        };

        Directory.CreateDirectory(TakeDirectory(projectId, take.Id));
        SaveTake(projectId, take);
        return take;
    }

    public TakeMeta? LoadTake(string projectId, string takeId)
    {
        var path = TakeMetaPath(projectId, takeId);
        return File.Exists(path) ? TakeMeta.FromJson(File.ReadAllText(path)) : null;
    }

    public IReadOnlyList<TakeMeta> ListTakes(string projectId)
    {
        var takesDirectory = TakesDirectory(projectId);
        if (!Directory.Exists(takesDirectory))
        {
            return [];
        }

        var takes = new List<TakeMeta>();
        foreach (var directory in Directory.EnumerateDirectories(takesDirectory).OrderBy(d => d, StringComparer.Ordinal))
        {
            var take = ReadOrSkip(() => LoadTake(projectId, Path.GetFileName(directory)));
            if (take is not null)
            {
                takes.Add(take);
            }
        }

        return takes;
    }

    public void SaveTake(string projectId, TakeMeta take) =>
        WriteAtomic(TakeMetaPath(projectId, take.Id), take.ToJson());

    /// <summary>Deletes a take with its video, log, transcript and proposals. There is no undo; the caller confirms first.</summary>
    public void DeleteTake(string projectId, string takeId)
    {
        var directory = TakeDirectory(projectId, takeId);
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }

        foreach (var proposal in ListProposals(projectId).Where(p => p.TakeId == takeId))
        {
            DeleteProposal(projectId, proposal.Id);
        }
    }

    // ---------------------------------------------------------------- transcript and events

    public void SaveTranscript(string projectId, string takeId, Transcript transcript) =>
        WriteAtomic(TranscriptPath(projectId, takeId), transcript.ToJson());

    public Transcript? LoadTranscript(string projectId, string takeId)
    {
        var path = TranscriptPath(projectId, takeId);
        return File.Exists(path) ? Transcript.FromJson(File.ReadAllText(path)) : null;
    }

    /// <summary>Appends events to the take's event log, masking secrets on the way.</summary>
    public EventLogWriter OpenEventLog(string projectId, string takeId) => new(EventsPath(projectId, takeId));

    public IReadOnlyList<EventRecord> LoadEvents(string projectId, string takeId) => EventLogReader.ReadAll(EventsPath(projectId, takeId));

    /// <summary>
    /// Moves the take's start to when its first frame really was, and shifts every event that carries
    /// a wall-clock time with it. ffmpeg needs up to a second to start capturing; without this,
    /// every command and click would sit that much too late on the timeline.
    /// </summary>
    public TakeMeta AlignStart(string projectId, TakeMeta take, DateTimeOffset startedAt)
    {
        var events = LoadEvents(projectId, take.Id);
        if (events.Count > 0)
        {
            var lines = events
                .Select(e => e.At is { } at ? e with { T = Math.Round(Math.Max(0, (at - startedAt).TotalSeconds), 3) } : e)
                .OrderBy(e => e.T)
                .Select(e => e.ToJsonLine() + "\n");
            WriteAtomic(EventsPath(projectId, take.Id), string.Concat(lines));
        }

        take.StartedAt = startedAt;
        SaveTake(projectId, take);
        return take;
    }

    // ---------------------------------------------------------------- edit proposals and plan

    /// <summary>Saves or updates a proposal file.</summary>
    public void SaveProposal(string projectId, EditProposal proposal)
    {
        if (string.IsNullOrEmpty(proposal.Id))
        {
            throw new ArgumentException("A proposal needs an id before it is saved.", nameof(proposal));
        }

        WriteAtomic(ProposalPath(projectId, proposal.Id), proposal.ToJson());
    }

    /// <summary>Saves a proposal whose text, range or region changed, and keeps the plan in step.</summary>
    public void UpdateProposal(string projectId, EditProposal proposal)
    {
        SaveProposal(projectId, proposal);
        RewritePlan(projectId);
    }

    public EditProposal? LoadProposal(string projectId, string proposalId)
    {
        var path = ProposalPath(projectId, proposalId);
        return File.Exists(path) ? EditProposal.FromJson(File.ReadAllText(path)) : null;
    }

    /// <summary>Lists proposals, optionally filtered by status, oldest first.</summary>
    public IReadOnlyList<EditProposal> ListProposals(string projectId, EditStatus? status = null)
    {
        var directory = ProposalsDirectory(projectId);
        if (!Directory.Exists(directory))
        {
            return [];
        }

        var proposals = new List<EditProposal>();
        foreach (var file in Directory.EnumerateFiles(directory, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            var proposal = ReadOrSkip(() => EditProposal.FromJson(File.ReadAllText(file)));
            if (proposal is not null && (status is null || proposal.Status == status))
            {
                proposals.Add(proposal);
            }
        }

        return proposals;
    }

    public void DeleteProposal(string projectId, string proposalId)
    {
        var path = ProposalPath(projectId, proposalId);
        if (File.Exists(path))
        {
            File.Delete(path);
            RewritePlan(projectId);
        }
    }

    /// <summary>Saves a change that spans several edits and rewrites the plan once.</summary>
    public void Apply(string projectId, EditChange change)
    {
        foreach (var id in change.Removed)
        {
            File.Delete(ProposalPath(projectId, id));
        }

        foreach (var edit in change.Saved)
        {
            SaveProposal(projectId, edit);
        }

        RewritePlan(projectId);
        if (change.Saved.FirstOrDefault(e => e.Status == EditStatus.Accepted) is { } accepted
            && LoadTake(projectId, accepted.TakeId) is { Status: < TakeStatus.Edited } take)
        {
            take.Status = TakeStatus.Edited;
            SaveTake(projectId, take);
        }
    }

    /// <summary>The accepted edits, in the order they should render.</summary>
    public IReadOnlyList<EditProposal> LoadPlan(string projectId)
    {
        var path = PlanPath(projectId);
        if (!File.Exists(path))
        {
            return [];
        }

        var plan = PlanFile.FromJson(File.ReadAllText(path));
        return plan.Edits;
    }

    /// <summary>
    /// Moves a proposal to accepted (or rejected, or back to proposed) and rewrites plan.json.
    /// The plan always mirrors the proposals, so nothing can drift.
    /// </summary>
    public void SetProposalStatus(string projectId, string proposalId, EditStatus status)
    {
        var proposal = LoadProposal(projectId, proposalId)
            ?? throw new InvalidOperationException($"Proposal '{proposalId}' not found in project '{projectId}'.");

        proposal.Status = status;
        SaveProposal(projectId, proposal);
        RewritePlan(projectId);

        if (status == EditStatus.Accepted && LoadTake(projectId, proposal.TakeId) is { Status: < TakeStatus.Edited } take)
        {
            take.Status = TakeStatus.Edited;
            SaveTake(projectId, take);
        }
    }

    /// <summary>
    /// Stores a fresh rough cut for a take and returns the proposals as saved. Waiting proposals of the
    /// previous rough cut are replaced. Everything with a verdict stays, and so do proposals from
    /// agents and the user; an edit the user already decided on is not proposed a second time.
    /// Ids are numbered per project, so the rough cuts of two takes never overwrite each other. Other
    /// helpers that suggest edits use their own prefix and never touch the rough cut.
    /// </summary>
    public IReadOnlyList<EditProposal> ReplaceProposals(string projectId, string takeId, IEnumerable<EditProposal> proposals, string idPrefix = RoughCutIdPrefix)
    {
        foreach (var stale in ListProposals(projectId).Where(p => p.TakeId == takeId && IsWaiting(p, idPrefix)))
        {
            File.Delete(ProposalPath(projectId, stale.Id));
        }

        var existing = ListProposals(projectId);
        var decided = existing.Where(p => p.TakeId == takeId && p.Status != EditStatus.Proposed).ToList();
        var usedIds = existing.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nextNumber = 1;

        var saved = new List<EditProposal>();
        foreach (var proposal in proposals)
        {
            if (decided.Any(d => IsSameEdit(d, proposal)))
            {
                continue;
            }

            string id;
            do
            {
                id = $"{idPrefix}{nextNumber++:000}";
            }
            while (!usedIds.Add(id));

            var numbered = proposal with { Id = id };
            SaveProposal(projectId, numbered);
            saved.Add(numbered);
        }

        RewritePlan(projectId);
        return saved;
    }

    private const string RoughCutIdPrefix = "rc-";

    private static bool IsWaiting(EditProposal proposal, string idPrefix) =>
        proposal.Status == EditStatus.Proposed && proposal.Id.StartsWith(idPrefix, StringComparison.Ordinal);

    private static bool IsSameEdit(EditProposal a, EditProposal b) =>
        a.Kind == b.Kind
        && Math.Abs(a.Start - b.Start) < 0.05
        && Math.Abs(a.End - b.End) < 0.05
        && string.Equals(a.Text, b.Text, StringComparison.Ordinal);

    private void RewritePlan(string projectId)
    {
        var accepted = ListProposals(projectId, EditStatus.Accepted)
            .OrderBy(p => p.TakeId, StringComparer.Ordinal)
            .ThenBy(p => p.Start)
            .ToList();

        WriteAtomic(PlanPath(projectId), new PlanFile { Edits = accepted }.ToJson());
    }

    // ---------------------------------------------------------------- brand kits

    public void SaveBrandKit(string projectId, BrandKit brandKit)
    {
        WriteAtomic(Path.Combine(BrandKitsDirectory(projectId), SafeId(brandKit.Id) + ".json"), brandKit.ToJson());
    }

    public BrandKit? LoadBrandKit(string projectId, string brandKitId)
    {
        var path = Path.Combine(BrandKitsDirectory(projectId), SafeId(brandKitId) + ".json");
        return File.Exists(path) ? BrandKit.FromJson(File.ReadAllText(path)) : null;
    }

    public IReadOnlyList<BrandKit> ListBrandKits(string projectId)
    {
        var directory = BrandKitsDirectory(projectId);
        if (!Directory.Exists(directory))
        {
            return [];
        }

        return Directory.EnumerateFiles(directory, "*.json")
            .OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => BrandKit.FromJson(File.ReadAllText(f)))
            .ToList();
    }

    // ---------------------------------------------------------------- helpers

    private string ProposalPath(string projectId, string proposalId) =>
        Path.Combine(ProposalsDirectory(projectId), SafeId(proposalId) + ".json");

    /// <summary>
    /// Ids become folder names and arrive from agents over MCP, so an id that is not a plain
    /// file name ("..", "a/b", "C:x") is refused before it can point outside the store.
    /// </summary>
    private static string SafeId(string id) =>
        !string.IsNullOrWhiteSpace(id)
        && id.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.')
        && !id.StartsWith('.')
            ? id
            : throw new ArgumentException($"'{id}' is not a valid id. Ids contain letters, digits, '-', '_' and '.'.", nameof(id));

    /// <summary>One damaged file must not hide every other project, take or proposal from the user.</summary>
    private static T? ReadOrSkip<T>(Func<T?> read) where T : class
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException or IOException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Writes a file atomically: temp file first, then move over the target. UTF-8 without BOM.</summary>
    internal static void WriteAtomic(string path, string content)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = $"{path}.{Guid.NewGuid():N}.tmp"; // unique: the app, the CLI and an agent may write at the same time
        File.WriteAllText(temp, content, new System.Text.UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }

    internal static string Slug(string name)
    {
        var builder = new StringBuilder();
        foreach (var c in name.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c))
            {
                builder.Append(c);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var slug = builder.ToString().Trim('-');
        return slug.Length == 0 ? "project" : slug.Length <= 32 ? slug : slug[..32];
    }

    private sealed class PlanFile
    {
        public List<EditProposal> Edits { get; init; } = [];

        public static PlanFile FromJson(string json) =>
            System.Text.Json.JsonSerializer.Deserialize<PlanFile>(json, ClapperJson.Options)
                ?? throw new InvalidDataException("Edit plan could not be parsed.");

        public string ToJson() => System.Text.Json.JsonSerializer.Serialize(this, ClapperJson.Options);
    }
}
