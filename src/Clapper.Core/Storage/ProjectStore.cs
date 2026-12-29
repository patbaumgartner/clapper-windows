using System.Text;
using Clapper.Core.Domain;
using Clapper.Core.Logging;

namespace Clapper.Core.Storage;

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

    public string ProjectDirectory(string projectId) => Path.Combine(ProjectsDirectory, projectId);

    public string ProjectFilePath(string projectId) => Path.Combine(ProjectDirectory(projectId), "project.json");

    public string TakesDirectory(string projectId) => Path.Combine(ProjectDirectory(projectId), "takes");

    public string TakeDirectory(string projectId, string takeId) => Path.Combine(TakesDirectory(projectId), takeId);

    public string TakeMetaPath(string projectId, string takeId) => Path.Combine(TakeDirectory(projectId, takeId), "meta.json");

    public string TranscriptPath(string projectId, string takeId) => Path.Combine(TakeDirectory(projectId, takeId), "transcript.json");

    public string EventsPath(string projectId, string takeId) => Path.Combine(TakeDirectory(projectId, takeId), "events.jsonl");

    public string ProposalsDirectory(string projectId) => Path.Combine(ProjectDirectory(projectId), "edits", "proposals");

    public string PlanPath(string projectId) => Path.Combine(ProjectDirectory(projectId), "edits", "plan.json");

    public string ExportsDirectory(string projectId) => Path.Combine(ProjectDirectory(projectId), "exports");

    public string BrandKitsDirectory(string projectId) => Path.Combine(ProjectDirectory(projectId), "brandkits");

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
            var project = LoadProject(Path.GetFileName(directory));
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
            var take = LoadTake(projectId, Path.GetFileName(directory));
            if (take is not null)
            {
                takes.Add(take);
            }
        }

        return takes;
    }

    public void SaveTake(string projectId, TakeMeta take) =>
        WriteAtomic(TakeMetaPath(projectId, take.Id), take.ToJson());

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

    // ---------------------------------------------------------------- edit proposals and plan

    /// <summary>Saves or updates a proposal file.</summary>
    public void SaveProposal(string projectId, EditProposal proposal)
    {
        if (string.IsNullOrEmpty(proposal.Id))
        {
            throw new ArgumentException("A proposal needs an id before it is saved.", nameof(proposal));
        }

        Directory.CreateDirectory(ProposalsDirectory(projectId));
        WriteAtomic(Path.Combine(ProposalsDirectory(projectId), proposal.Id + ".json"), proposal.ToJson());
    }

    public EditProposal? LoadProposal(string projectId, string proposalId)
    {
        var path = Path.Combine(ProposalsDirectory(projectId), proposalId + ".json");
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
            var proposal = EditProposal.FromJson(File.ReadAllText(file));
            if (status is null || proposal.Status == status)
            {
                proposals.Add(proposal);
            }
        }

        return proposals;
    }

    public void DeleteProposal(string projectId, string proposalId)
    {
        var path = Path.Combine(ProposalsDirectory(projectId), proposalId + ".json");
        if (File.Exists(path))
        {
            File.Delete(path);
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
    }

    /// <summary>Replaces the whole set of proposals for a take (used by the rough-cut engine).</summary>
    public IReadOnlyList<EditProposal> ReplaceProposals(string projectId, string takeId, IEnumerable<EditProposal> proposals)
    {
        var directory = ProposalsDirectory(projectId);
        if (Directory.Exists(directory))
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
            {
                var existing = EditProposal.FromJson(File.ReadAllText(file));
                if (string.Equals(existing.TakeId, takeId, StringComparison.Ordinal) && existing.Status == EditStatus.Proposed)
                {
                    File.Delete(file);
                }
            }
        }

        var saved = new List<EditProposal>();
        foreach (var proposal in proposals)
        {
            SaveProposal(projectId, proposal);
            saved.Add(proposal);
        }

        return saved;
    }

    private void RewritePlan(string projectId)
    {
        var accepted = ListProposals(projectId, EditStatus.Accepted)
            .OrderBy(p => p.TakeId, StringComparer.Ordinal)
            .ThenBy(p => p.Start)
            .ToList();

        Directory.CreateDirectory(Path.GetDirectoryName(PlanPath(projectId))!);
        WriteAtomic(PlanPath(projectId), new PlanFile { Edits = accepted }.ToJson());
    }

    // ---------------------------------------------------------------- brand kits

    public void SaveBrandKit(string projectId, BrandKit brandKit)
    {
        Directory.CreateDirectory(BrandKitsDirectory(projectId));
        WriteAtomic(Path.Combine(BrandKitsDirectory(projectId), brandKit.Id + ".json"), brandKit.ToJson());
    }

    public BrandKit? LoadBrandKit(string projectId, string brandKitId)
    {
        var path = Path.Combine(BrandKitsDirectory(projectId), brandKitId + ".json");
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

    /// <summary>Writes a file atomically: temp file first, then move over the target. UTF-8 without BOM.</summary>
    internal static void WriteAtomic(string path, string content)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = path + ".tmp";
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
