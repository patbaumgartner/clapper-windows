using PatBaumgartner.Clapper.Core.Domain;

namespace PatBaumgartner.Clapper.Core.Editing;

/// <summary>What one action of the user does to the edits of a take. It is applied, and taken back, as a whole.</summary>
/// <param name="Saved">Edits that are new or changed.</param>
/// <param name="Removed">Ids of edits that are gone.</param>
public sealed record EditChange(IReadOnlyList<EditProposal> Saved, IReadOnlyList<string> Removed)
{
    public bool IsEmpty => Saved.Count == 0 && Removed.Count == 0;

    public IEnumerable<string> Ids => Saved.Select(e => e.Id).Concat(Removed);

    /// <summary>An edit the user made by hand. It is their own decision, so it needs no review.</summary>
    public static EditProposal ByUser(string takeId, EditKind kind, double start, double end, string reason = "Added by you") => new()
    {
        Id = $"user-{Guid.NewGuid().ToString("N")[..12]}",
        TakeId = takeId,
        Kind = kind,
        Start = Math.Round(start, 2),
        End = Math.Round(end, 2),
        Reason = reason,
        ProposedBy = "user",
        Status = EditStatus.Accepted,
    };
}
