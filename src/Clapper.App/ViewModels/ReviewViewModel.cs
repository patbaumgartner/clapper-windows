using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using Clapper.Core.Domain;
using Clapper.Core.Editing;
using Clapper.Core.Export;
using Clapper.Core.Runtime;
using Clapper.Core.Stats;
using Clapper.Core.Storage;
using Clapper.Core.Transcription;

namespace Clapper.App.ViewModels;

/// <summary>The suggestions for the selected take, the user's verdicts, and what the video becomes with them.</summary>
public sealed class ReviewViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly ProjectStore _store;

    public ReviewViewModel(MainViewModel main, ProjectStore store)
    {
        _main = main;
        _store = store;
        NewEdit = new NewEditViewModel(this);
        FindEditsCommand = new RelayCommand(() => _ = FindEditsAsync(), () => _main.HasTake && !_main.IsBusy);
        AcceptCommand = new RelayCommand(item => Decide(item, EditStatus.Accepted));
        RejectCommand = new RelayCommand(item => Decide(item, EditStatus.Rejected));
        UndoCommand = new RelayCommand(item => Decide(item, EditStatus.Proposed));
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

        var canListen = take.HasAudio && !HasTranscript && ToolLocator.Whisper is not null && HasWhisperModel();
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

        var hint = HasTranscript || !take.HasAudio ? string.Empty : " Install whisper.cpp to also find filler words and pauses.";
        _main.Notify(found == 0
            ? $"Nothing to tidy up here.{hint}"
            : $"{found} suggestion{(found == 1 ? string.Empty : "s")}. Nothing changes until you say yes.{hint}");
    }

    private static bool HasWhisperModel()
    {
        try
        {
            return TranscriptionService.FindModel().Length > 0;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private void Decide(object? parameter, EditStatus status)
    {
        if (parameter is not ProposalItem item || _main.SelectedProject is not { } project)
        {
            return;
        }

        _main.Try(() =>
        {
            _store.SetProposalStatus(project.Id, item.Id, status);
            Refresh();
        });
    }

    private void AcceptAll()
    {
        if (_main.SelectedProject is not { } project)
        {
            return;
        }

        _main.Try(() =>
        {
            foreach (var item in Items.Where(i => i.IsWaiting).ToList())
            {
                _store.SetProposalStatus(project.Id, item.Id, EditStatus.Accepted);
            }

            Refresh();
        });
    }

    /// <summary>Saves an edit the user made by hand. It is their own decision, so it needs no review.</summary>
    public void Add(EditKind kind, double start, double end, EditRegion? region, string? text)
    {
        if (_main is not { SelectedProject: { } project, SelectedTake: { } take })
        {
            return;
        }

        _main.Try(() =>
        {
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
            _store.SaveProposal(project.Id, proposal);
            _store.SetProposalStatus(project.Id, proposal.Id, EditStatus.Accepted);
            Refresh();
        });
    }

    private void SaveText(ProposalItem item)
    {
        if (_main.SelectedProject is { } project)
        {
            _main.Try(() =>
            {
                _store.UpdateProposal(project.Id, item.Proposal);
                Refresh();
            });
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
