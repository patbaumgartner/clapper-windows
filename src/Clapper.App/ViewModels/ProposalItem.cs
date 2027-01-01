using System.Globalization;
using PatBaumgartner.Clapper.Core.Domain;

namespace PatBaumgartner.Clapper.App.ViewModels;

/// <summary>One suggested edit, in words a person would use.</summary>
public sealed class ProposalItem(EditProposal proposal, Action<ProposalItem> textChanged) : ObservableObject
{
    public EditProposal Proposal { get; } = proposal;

    public string Id => Proposal.Id;

    public EditKind Kind => Proposal.Kind;

    public double Start => Proposal.Start;

    public string Title => Proposal.Kind switch
    {
        EditKind.Cut => $"Cut {Format.Length(Proposal.End - Proposal.Start)}",
        EditKind.SpeedUp => string.Create(CultureInfo.InvariantCulture, $"Speed up {Proposal.Speed ?? 1:0.#}×"),
        EditKind.Zoom => "Zoom in",
        EditKind.Blur => "Hide an area",
        EditKind.Chapter => "Chapter",
        EditKind.Camera => Proposal.Camera switch
        {
            CameraLook.Full => "Camera full screen",
            CameraLook.Hidden => "Camera hidden",
            _ => "Camera moved",
        },
        _ => "Title",
    };

    public string When => Proposal.Kind == EditKind.Chapter
        ? Format.Clock(Proposal.Start)
        : $"{Format.Clock(Proposal.Start)} – {Format.Clock(Proposal.End)}";

    public string Reason => Proposal.Reason.Length == 0 ? string.Empty : char.ToUpper(Proposal.Reason[0], CultureInfo.CurrentCulture) + Proposal.Reason[1..];

    /// <summary>Chapters and titles show their text instead, so the reason would say the same twice.</summary>
    public bool ShowsReason => !HasText;

    public bool HasText => Proposal.Kind is EditKind.Chapter or EditKind.Title;

    public string Text
    {
        get => Proposal.Text ?? string.Empty;
        set
        {
            var text = value.Trim();
            if (text.Length > 0 && text != Proposal.Text)
            {
                Proposal.Text = text;
                textChanged(this);
            }

            OnPropertyChanged();
        }
    }

    public bool IsWaiting => Proposal.Status == EditStatus.Proposed;

    public bool IsAccepted => Proposal.Status == EditStatus.Accepted;

    public bool IsRejected => Proposal.Status == EditStatus.Rejected;

    public bool IsDecided => !IsWaiting;

    /// <summary>Added by hand in the app. There is no suggestion to go back to, so it can be removed for good.</summary>
    public bool IsMine => Proposal.ProposedBy == "user";

    public string Verdict => IsAccepted ? "In the video" : "Left out";

    /// <summary>What a screen reader says for the whole card.</summary>
    public string Summary => $"{Title}, {When}. {(HasText ? Text : Reason)}. {(IsWaiting ? "Waiting for your decision" : Verdict)}.";
}
