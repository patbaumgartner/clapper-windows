using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using PatBaumgartner.Clapper.Core.Domain;
using PatBaumgartner.Clapper.Core.Editing;
using PatBaumgartner.Clapper.Core.Export;
using PatBaumgartner.Clapper.Core.Runtime;
using PatBaumgartner.Clapper.Core.Slides;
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
        FindSlidesCommand = new RelayCommand(() => _ = FindSlidesAsync(), () => _main.HasTake && !_main.IsBusy);
        ListenCommand = new RelayCommand(() => _ = ListenAsync(), () => _main.HasTake && !_main.IsBusy);
        ListenAgainCommand = new RelayCommand(ListenAgain, () => !_main.IsBusy);
        CutSentencesCommand = new RelayCommand(CutOrRestoreSentences, () => SelectedSentences.Count > 0);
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

    public bool ShowsChapters => ShowsEdits && HasChapters;

    public bool OffersSlides => ShowsEdits && !HasChapters;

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

    // ---------------------------------------------------------------- editing by text

    /// <summary>What was said, sentence by sentence. Empty without a transcript.</summary>
    public ObservableCollection<SentenceItem> SpokenSentences { get; } = [];

    private (string Path, DateTime Written, long Length)? _transcript;

    private bool _showsText;
    /// <summary>True for the text of the take, false for the list of edits.</summary>
    public bool ShowsText
    {
        get => _showsText && CanShowText;
        set
        {
            _listensAgain = false;
            Set(ref _showsText, value, [nameof(ShowsEdits), nameof(ShowsNoEdits), nameof(ShowsSentences), nameof(ShowsNoText), nameof(CanAcceptAll), nameof(ShowsChapters), nameof(OffersSlides)]);
        }
    }

    public bool CanShowText => HasTranscript || _main.SelectedTake?.HasAudio == true;

    public bool ShowsEdits { get => !ShowsText; set => ShowsText = !value; }

    public bool ShowsNoEdits => ShowsEdits && !HasItems;

    public bool ShowsSentences => ShowsText && HasTranscript && !_listensAgain;

    public bool ShowsNoText => ShowsText && (!HasTranscript || _listensAgain);

    private bool _listensAgain;

    /// <summary>"Detect the language", and then every language under its own name; the one of this PC comes first.</summary>
    public IReadOnlyList<SpokenLanguage> Languages { get; } =
    [
        new(SpokenLanguages.Detect, "Detect the language"),
        .. SpokenLanguages.All.OrderBy(l => l.Code != CultureInfo.CurrentUICulture.TwoLetterISOLanguageName && l.Code != CultureInfo.CurrentCulture.TwoLetterISOLanguageName),
    ];

    public string SpokenLanguage
    {
        get => _main.Settings.SpokenLanguage;
        set
        {
            _main.SaveSettings(settings => settings with { SpokenLanguage = value ?? SpokenLanguages.Detect });
            OnPropertyChanged(nameof(SpokenLanguage));
        }
    }

    private string _heardLanguage = string.Empty;
    /// <summary>The language of the text that is shown.</summary>
    public string HeardLanguage { get => _heardLanguage; private set => Set(ref _heardLanguage, value); }

    public ICommand ListenAgainCommand { get; }

    /// <summary>Offers the language again, for when it was detected wrong. The text stays until there is a new one.</summary>
    private void ListenAgain()
    {
        _listensAgain = true;
        OnPropertyChanged(nameof(ShowsSentences));
        OnPropertyChanged(nameof(ShowsNoText));
    }

    /// <summary>Names and terms of the project, as one text with commas.</summary>
    public string Words
    {
        get => _main.SelectedProject is { } project ? string.Join(", ", _store.LoadProject(project.Id)?.Words ?? []) : string.Empty;
        set
        {
            _main.Try(() =>
            {
                if (_main.SelectedProject is { } selected && _store.LoadProject(selected.Id) is { } project)
                {
                    KnownWords.Set(_store, project, KnownWords.Parse(value));
                }
            });
            OnPropertyChanged();
        }
    }

    private const string ListeningText = "Listening to your take. This stays on your PC.";

    private TranscriptionOptions Listening => new() { Language = SpokenLanguage };

    public bool CanAcceptAll => ShowsEdits && HasWaiting;

    private IReadOnlyList<SentenceItem> _selectedSentences = [];
    public IReadOnlyList<SentenceItem> SelectedSentences
    {
        get => _selectedSentences;
        set => Set(ref _selectedSentences, value, [nameof(SentenceAction)]);
    }

    /// <summary>What the button under the text does with the selected sentences.</summary>
    public string SentenceAction => (SelectedSentences.Count, SelectedSentences.Count > 0 && SelectedSentences.All(s => s.IsCut)) switch
    {
        (0, _) => "Select what should go",
        (1, false) => "Cut this sentence",
        (1, true) => "Bring it back",
        (var count, false) => $"Cut {count} sentences",
        (var count, true) => $"Bring {count} sentences back",
    };

    public ICommand ListenCommand { get; }
    public ICommand CutSentencesCommand { get; }

    /// <summary>Cuts the selected sentences; when all of them are cut already, brings them back.</summary>
    private void CutOrRestoreSentences()
    {
        if (_main.SelectedTake is not { } take)
        {
            return;
        }

        _main.Try(() =>
        {
            var sentences = SpokenSentences.Select(s => s.Sentence).ToList();
            var numbers = SelectedSentences.Select(s => s.Number).ToList();
            var edits = Items.Select(i => i.Proposal).ToList();
            Apply(SelectedSentences.All(s => s.IsCut)
                ? Sentences.Restore(sentences, numbers, edits, take.Id, take.DurationSeconds)
                : Sentences.Cut(sentences, numbers, edits, take.Id, take.DurationSeconds));
        });
    }

    /// <summary>Marks the sentence under the playhead. Returns it when it is another one than before.</summary>
    public SentenceItem? MarkCurrent(double time)
    {
        var current = SpokenSentences.LastOrDefault(s => s.Start <= time + 0.05);
        if (current is null or { IsCurrent: true })
        {
            return null;
        }

        foreach (var sentence in SpokenSentences)
        {
            sentence.IsCurrent = sentence == current;
        }

        return current;
    }

    private void ShowSentences(string transcriptPath, IReadOnlyList<EditProposal> edits)
    {
        HasTranscript = File.Exists(transcriptPath);
        (string, DateTime, long)? file = HasTranscript ? (transcriptPath, File.GetLastWriteTimeUtc(transcriptPath), new FileInfo(transcriptPath).Length) : null;
        if (file != _transcript)
        {
            _transcript = file;
            var transcript = file is null ? new Transcript() : Transcript.FromJson(File.ReadAllText(transcriptPath));
            Fill(Sentences.Split(transcript));
            HeardLanguage = SpokenLanguages.NameOf(transcript.Language);
        }

        var cuts = edits.Where(e => e is { Kind: EditKind.Cut, Status: EditStatus.Accepted }).ToList();
        foreach (var sentence in SpokenSentences)
        {
            sentence.Update(cuts);
        }
    }

    /// <summary>Rows that say the same stay, so a correction does not scroll a long lecture back to its start.</summary>
    private void Fill(IReadOnlyList<Sentence> sentences)
    {
        for (var i = 0; i < sentences.Count; i++)
        {
            if (i == SpokenSentences.Count)
            {
                SpokenSentences.Add(new SentenceItem(sentences[i]));
            }
            else if (!SpokenSentences[i].Sentence.Words.Select(Spoken).SequenceEqual(sentences[i].Words.Select(Spoken)))
            {
                SpokenSentences[i] = new SentenceItem(sentences[i]);
            }
        }

        while (SpokenSentences.Count > sentences.Count)
        {
            SpokenSentences.RemoveAt(SpokenSentences.Count - 1);
        }

        SelectedSentences = [.. SelectedSentences.Where(SpokenSentences.Contains)];

        static (string, double, double) Spoken(TranscriptWord word) => (word.Text, word.Start, word.End);
    }

    /// <summary>Opens the sentence for correcting what was misheard.</summary>
    public void StartCorrecting(SentenceItem sentence)
    {
        foreach (var other in SpokenSentences)
        {
            other.Draft = other == sentence ? sentence.Sentence.Text : null;
        }
    }

    /// <summary>
    /// Saves the corrected sentence. When it was one word and the same mistake is somewhere else too,
    /// offers to put it right there as well.
    /// </summary>
    public void FinishCorrecting(SentenceItem sentence, bool save)
    {
        var (before, after) = (sentence.Sentence.Text, sentence.Draft?.Trim());
        sentence.Draft = null;
        if (!save || string.IsNullOrEmpty(after) || after == before)
        {
            return;
        }

        Correct(transcript => Corrections.Sentence(transcript, sentence.Number, after));
        var found = Corrections.Find(before, after);
        if (_main.SelectedProject is { } project)
        {
            _main.Try(() => KnownWords.Learn(_store, project.Id, found));
            OnPropertyChanged(nameof(Words));
        }

        if (found is { } misheard && LoadTranscript() is { } now
            && Corrections.Everywhere(now, misheard).Count is > 0 and var more)
        {
            _main.Notify($"“{misheard.Wrong}” is in {more} more place{(more == 1 ? string.Empty : "s")}.", "Correct them too",
                () => Correct(transcript => Corrections.Everywhere(transcript, misheard).Transcript));
        }
    }

    /// <summary>Two quick changes can carry the same time on disk, so what this app writes is always read again.</summary>
    private void SaveText(string projectId, string takeId, Transcript transcript)
    {
        _store.SaveTranscript(projectId, takeId, transcript);
        _transcript = null;
    }

    private Transcript? LoadTranscript() =>
        _main is { SelectedProject: { } project, SelectedTake: { } take } ? _store.LoadTranscript(project.Id, take.Id) : null;

    private void Correct(Func<Transcript, Transcript> correct)
    {
        if (_main is { SelectedProject: { } project, SelectedTake: { } take })
        {
            Change([], () =>
            {
                if (LoadTranscript() is { } transcript)
                {
                    SaveText(project.Id, take.Id, correct(transcript));
                }
            }, changesText: true);
        }
    }

    /// <summary>Turns speech into text, and nothing else.</summary>
    public async Task ListenAsync()
    {
        if (_main is not { SelectedProject: { } project, SelectedTake: { } take })
        {
            return;
        }

        _main.Setup.Check();
        if (_main.Setup.IsSpeechMissing)
        {
            _main.Notify("Clapper needs speech to text for this. It runs on your PC.", "Set it up", () => _ = _main.Setup.InstallSpeechAsync());
            return;
        }

        if (await _main.RunAsync(ListeningText, cancellation =>
            new TranscriptionService(new ProcessRunner()).Transcribe(_store, project.Id, take.Id, Listening, _main.ProgressOf(ListeningText), cancellation)))
        {
            _listensAgain = false;
            _undo.Clear(); // what was corrected before belongs to the old text
            _redo.Clear();
        }

        _main.RefreshTakes();
    }

    // ---------------------------------------------------------------- the camera

    /// <summary>Puts the camera somewhere from a moment of the take on. Dragging it again later makes it move there.</summary>
    public void PlaceCamera(double at, CameraLook look, EditRegion? region)
    {
        if (_main.SelectedTake is { } take)
        {
            _main.Try(() => Apply(CameraMoves.Place(Items.Select(i => i.Proposal).ToList(), take.Id, take.DurationSeconds, at, look, region)));
        }
    }

    private void Apply(EditChange change)
    {
        if (_main.SelectedProject is { } project && !change.IsEmpty)
        {
            Change(change.Ids.ToList(), () => _store.Apply(project.Id, change));
        }
    }

    // ---------------------------------------------------------------- commands

    public ICommand FindEditsCommand { get; }
    public ICommand AcceptCommand { get; }
    public ICommand RejectCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand StepBackCommand { get; }
    public ICommand StepForwardCommand { get; }
    public ICommand AcceptAllCommand { get; }
    public ICommand CopyChaptersCommand { get; }
    public ICommand FindSlidesCommand { get; }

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
            _main.Try(() => ShowSentences(_store.TranscriptPath(project.Id, take.Id), proposals));
        }

        _selected = Items.FirstOrDefault(i => i.Id == selectedId);
        foreach (var name in new[]
        {
            nameof(Selected), nameof(Words), nameof(WaitingCount), nameof(HasItems), nameof(HasWaiting), nameof(HasChapters),
            nameof(HasTranscript), nameof(Summary), nameof(OutputDuration), nameof(CanShowText), nameof(ShowsText), nameof(ShowsEdits),
            nameof(ShowsNoEdits), nameof(ShowsSentences), nameof(ShowsNoText), nameof(CanAcceptAll), nameof(ShowsChapters), nameof(OffersSlides), nameof(SentenceAction),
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
        var done = await _main.RunAsync(canListen ? ListeningText : "Looking for edits…", cancellation =>
        {
            if (canListen)
            {
                new TranscriptionService(new ProcessRunner()).Transcribe(_store, project.Id, take.Id, Listening, _main.ProgressOf(ListeningText), cancellation);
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

    /// <summary>Suggests a chapter for every slide.</summary>
    public async Task FindSlidesAsync()
    {
        if (_main is not { SelectedProject: { } project, SelectedTake: { } take })
        {
            return;
        }

        var found = 0;
        if (await _main.RunAsync("Looking for new slides…", cancellation =>
            found = new SlideChapters(new ProcessRunner()).Suggest(_store, project.Id, _store.LoadTake(project.Id, take.Id)!, _main.ProgressOf("Looking for new slides…"), cancellation).Count))
        {
            _main.RefreshTakes();
            _main.Notify(found == 0
                ? "No new slides found in this take."
                : $"{found} chapter{(found == 1 ? string.Empty : "s")} suggested, one for every slide. Keep those you like.");
        }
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
    /// <param name="Edits">The edits the change touched.</param>
    /// <param name="Text">What was said, when the change corrected it.</param>
    private sealed record Snapshot(IReadOnlyDictionary<string, EditProposal?> Edits, Transcript? Text);

    private Snapshot Remember(string projectId, IEnumerable<string> ids, bool withText) =>
        new(ids.ToDictionary(id => id, id => _store.LoadProposal(projectId, id)), withText ? LoadTranscript() : null);

    /// <summary>Every change the user makes goes through here, so each one can be taken back.</summary>
    private void Change(IReadOnlyList<string> ids, Action change, bool changesText = false)
    {
        if (_main.SelectedProject is not { } project)
        {
            return;
        }

        _main.Try(() =>
        {
            var before = Remember(project.Id, ids, changesText);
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
            var now = Remember(project.Id, target.Edits.Keys, target.Text is not null);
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

            if (target.Text is { } text && _main.SelectedTake is { } take)
            {
                SaveText(project.Id, take.Id, text);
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
        if (_main.SelectedTake is not { } take)
        {
            return;
        }

        Apply(new EditChange([EditChange.ByUser(take.Id, kind, start, end) with
        {
            Region = region,
            Text = text,
            Speed = kind == EditKind.SpeedUp ? 4 : null,
        }], []));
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
