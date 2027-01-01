using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;
using PatBaumgartner.Clapper.Core.Export;
using PatBaumgartner.Clapper.Core.Runtime;
using PatBaumgartner.Clapper.Core.Stats;
using PatBaumgartner.Clapper.Core.Storage;
using PatBaumgartner.Clapper.Core.Transcription;

namespace PatBaumgartner.Clapper.App.ViewModels;

/// <summary>The suggestions for the selected take, the user's verdicts, and what the video becomes with them.</summary>
public sealed class ReviewViewModel : ObservableObject
{
    /// <summary>Shorter edits cannot be seen or heard, and could not be grabbed again.</summary>
    public const double ShortestEdit = 0.1;

    private readonly MainViewModel _main;
    private readonly ProjectStore _store;
    private readonly Stack<Snapshot> _undo = [];
    private readonly Stack<Snapshot> _redo = [];
    private (string? ProjectId, string? TakeId) _shown;

    public ReviewViewModel(MainViewModel main, ProjectStore store)
    {
        _main = main;
        _store = store;
        NewEdit = new NewEditViewModel(this);
        FindEditsCommand = new RelayCommand(() => _ = FindEditsAsync(), () => _main.HasTake && !_main.IsBusy);
        AcceptCommand = new RelayCommand(item => Decide(item, EditStatus.Accepted));
        RejectCommand = new RelayCommand(item => Decide(item, EditStatus.Rejected));
        UndoCommand = new RelayCommand(item => Decide(item, EditStatus.Proposed));
        RemoveCommand = new RelayCommand(Remove);
        StepBackCommand = new RelayCommand(() => Step(_undo, _redo), () => _undo.Count > 0);
        StepForwardCommand = new RelayCommand(() => Step(_redo, _undo), () => _redo.Count > 0);
        AcceptAllCommand = new RelayCommand(AcceptAll, () => WaitingCount > 0);
        CopyChaptersCommand = new RelayCommand(CopyChapters);
    }

    /// <summary>Raised when the render plan or the selection changed and the preview has to follow.</summary>
    public event EventHandler? PlanChanged;

    public ObservableCollection<ProposalItem> Items { get; } = [];

    public NewEditViewModel NewEdit { get; }

    /// <summary>The accepted edits, compiled the same way the export compiles them.</summary>
    public IReadOnlyList<RenderSegment> Segments { get; private set; } = [];

    public IReadOnlyList<EditProposal> Titles { get; private set; } = [];

    private ProposalItem? _selected;
    public ProposalItem? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value))
            {
                PlanChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public int WaitingCount => Items.Count(i => i.IsWaiting);

    public bool HasItems => Items.Count > 0;

    public bool HasWaiting => WaitingCount > 0;

    public bool HasChapters => Items.Any(i => i is { Kind: EditKind.Chapter, IsAccepted: true });

    public bool HasTranscript { get; private set; }

    public double OutputDuration => Segments.Sum(s => s.OutputDuration);

    public string Summary
    {
        get
        {
            if (!_main.HasTake)
            {
                return string.Empty;
            }

            var saved = (_main.SelectedTake?.DurationSeconds ?? 0) - OutputDuration;
            return saved > 0.05
                ? $"Your video: {Format.Clock(OutputDuration)}, {Format.Length(saved)} shorter"
                : $"Your video: {Format.Clock(OutputDuration)}";
        }
    }

    public ICommand FindEditsCommand { get; }
    public ICommand AcceptCommand { get; }
    public ICommand RejectCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand StepBackCommand { get; }
    public ICommand StepForwardCommand { get; }
    public ICommand AcceptAllCommand { get; }
    public ICommand CopyChaptersCommand { get; }

    /// <summary>Reads everything again from disk; an agent or the CLI may have changed it.</summary>
    public void Refresh()
    {
        var selectedId = Selected?.Id;
        Items.Clear();
        Segments = [];
        Titles = [];
        HasTranscript = false;

        var shown = (_main.SelectedProject?.Id, _main.SelectedTake?.Id);
        if (shown != _shown)
        {
            _shown = shown;
            _undo.Clear();
            _redo.Clear();
        }

        if (_main is { SelectedProject: { } project, SelectedTake: { } take })
        {
            var proposals = _store.ListProposals(project.Id).Where(p => p.TakeId == take.Id).ToList();
            foreach (var proposal in proposals.OrderBy(p => p.Start).ThenBy(p => p.End))
            {
                Items.Add(new ProposalItem(proposal, SaveText));
            }

            Segments = TimelineCompiler.Compile(take.Id, take.DurationSeconds, proposals);
            Titles = proposals.Where(p => p is { Kind: EditKind.Title, Status: EditStatus.Accepted }).ToList();
            HasTranscript = File.Exists(_store.TranscriptPath(project.Id, take.Id));
        }

        _selected = Items.FirstOrDefault(i => i.Id == selectedId);
        foreach (var name in new[]
        {
            nameof(Selected), nameof(WaitingCount), nameof(HasItems), nameof(HasWaiting), nameof(HasChapters),
            nameof(HasTranscript), nameof(Summary), nameof(OutputDuration),
        })
        {
            OnPropertyChanged(name);
        }

        PlanChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The automatic first pass. With whisper installed it listens to the take first, because most
    /// of what can go (fillers, pauses, restarts) is only in the words.
    /// </summary>
    public async Task FindEditsAsync()
    {
        if (_main is not { SelectedProject: { } project, SelectedTake: { } take })
        {
            return;
        }

        _main.Setup.Check();
        var canListen = take.HasAudio && !HasTranscript && !_main.Setup.IsSpeechMissing;
        var found = 0;
        var done = await _main.RunAsync(canListen ? "Listening to your take. This stays on your PC." : "Looking for edits…", cancellation =>
        {
            if (canListen)
            {
                new TranscriptionService(new ProcessRunner()).Transcribe(_store, project.Id, take.Id, cancellationToken: cancellation);
            }

            found = RoughCutEngine.Run(_store, project.Id, _store.LoadTake(project.Id, take.Id)!).Count;
        });

        _main.RefreshTakes();
        if (!done)
        {
            return;
        }

        var offer = take.HasAudio && !HasTranscript && _main.Setup.IsSpeechMissing;
        var hint = offer ? " Clapper finds more, like filler words, when it can listen." : string.Empty;
        _main.Notify(
            found == 0
                ? $"Nothing to tidy up here.{hint}"
                : $"{found} suggestion{(found == 1 ? string.Empty : "s")}. Nothing changes until you say yes.{hint}",
            offer ? "Set it up" : null,
            offer ? () => _ = _main.Setup.InstallSpeechAsync() : null);
    }

    private void Decide(object? parameter, EditStatus status)
    {
        if (parameter is not ProposalItem item || _main.SelectedProject is not { } project)
        {
            return;
        }

        Change([item.Id], () => _store.SetProposalStatus(project.Id, item.Id, status));
    }

    /// <summary>Decides about the selected edit and goes on to the next one that waits, for reviewing by keyboard.</summary>
    public void DecideSelected(bool accept)
    {
        if (Selected is not { } item)
        {
            return;
        }

        if (!accept && item.IsMine)
        {
            Remove(item);
            return;
        }

        Decide(item, accept ? EditStatus.Accepted : EditStatus.Rejected);
        Selected = Items.SkipWhile(i => i.Id != item.Id).FirstOrDefault(i => i.IsWaiting)
            ?? Items.FirstOrDefault(i => i.IsWaiting)
            ?? Selected;
    }

    /// <summary>Moves an edit to another time. Its verdict stays.</summary>
    public void Move(ProposalItem item, double start, double end)
    {
        if (_main is not { SelectedProject: { } project, SelectedTake: { } take })
        {
            return;
        }

        var isPoint = item.Kind == EditKind.Chapter;
        var shortest = isPoint ? 0 : ShortestEdit;
        start = Math.Round(Math.Clamp(start, 0, Math.Max(0, take.DurationSeconds - shortest)), 2);
        end = isPoint ? start : Math.Round(Math.Max(start + shortest, Math.Min(end, take.DurationSeconds)), 2);
        Change([item.Id], () => _store.UpdateProposal(project.Id, item.Proposal with { Start = start, End = end }));
    }

    private void Remove(object? parameter)
    {
        if (parameter is ProposalItem item && _main.SelectedProject is { } project)
        {
            Change([item.Id], () => _store.DeleteProposal(project.Id, item.Id));
        }
    }

    // ---------------------------------------------------------------- undo

    /// <summary>Edits the way they were before a change; null for one that did not exist.</summary>
    private sealed record Snapshot(IReadOnlyDictionary<string, EditProposal?> Edits);

    private Snapshot Remember(string projectId, IEnumerable<string> ids) =>
        new(ids.ToDictionary(id => id, id => _store.LoadProposal(projectId, id)));

    /// <summary>Every change the user makes goes through here, so each one can be taken back.</summary>
    private void Change(IReadOnlyList<string> ids, Action change)
    {
        if (_main.SelectedProject is not { } project)
        {
            return;
        }

        _main.Try(() =>
        {
            var before = Remember(project.Id, ids);
            change();
            _undo.Push(before);
            _redo.Clear();
            Refresh();
        });
    }

    private void Step(Stack<Snapshot> from, Stack<Snapshot> to)
    {
        if (_main.SelectedProject is not { } project || from.Count == 0)
        {
            return;
        }

        _main.Try(() =>
        {
            var target = from.Pop();
            var now = Remember(project.Id, target.Edits.Keys);
            foreach (var (id, edit) in target.Edits)
            {
                if (edit is null)
                {
                    _store.DeleteProposal(project.Id, id);
                }
                else
                {
                    _store.UpdateProposal(project.Id, edit);
                }
            }

            to.Push(now);
            Refresh();
        });
    }

    private void AcceptAll()
    {
        if (_main.SelectedProject is not { } project)
        {
            return;
        }

        var ids = Items.Where(i => i.IsWaiting).Select(i => i.Id).ToList();
        Change(ids, () => ids.ForEach(id => _store.SetProposalStatus(project.Id, id, EditStatus.Accepted)));
    }

    /// <summary>Saves an edit the user made by hand. It is their own decision, so it needs no review.</summary>
    public void Add(EditKind kind, double start, double end, EditRegion? region, string? text)
    {
        if (_main is not { SelectedProject: { } project, SelectedTake: { } take })
        {
            return;
        }

        var proposal = new EditProposal
        {
            Id = $"user-{Guid.NewGuid().ToString("N")[..12]}",
            TakeId = take.Id,
            Kind = kind,
            Start = Math.Round(start, 2),
            End = Math.Round(end, 2),
            Region = region,
            Text = text,
            Speed = kind == EditKind.SpeedUp ? 4 : null,
            Reason = "Added by you",
            ProposedBy = "user",
        };
        Change([proposal.Id], () =>
        {
            _store.SaveProposal(project.Id, proposal);
            _store.SetProposalStatus(project.Id, proposal.Id, EditStatus.Accepted);
        });
    }

    private void SaveText(ProposalItem item)
    {
        if (_main.SelectedProject is { } project)
        {
            Change([item.Id], () => _store.UpdateProposal(project.Id, item.Proposal));
        }
    }

    private void CopyChapters()
    {
        if (_main is not { SelectedProject: { } project, SelectedTake: { } take })
        {
            return;
        }

        var chapters = ExportService.PreviewChapters(_store, project.Id, take.Id);
        _main.Shell.CopyText(string.Join(Environment.NewLine, chapters.Select(c => $"{Format.Clock(c.At)} {c.Title}")));
        _main.Notify("Chapters copied. Paste them into your YouTube description.");
    }
}
