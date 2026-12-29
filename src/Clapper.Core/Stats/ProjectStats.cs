using Clapper.Core.Domain;

namespace Clapper.Core.Stats;

/// <summary>Numbers that tell the story of a project: what was recorded, what was proposed, what was saved.</summary>
/// <param name="TakeCount">Number of takes in the project.</param>
/// <param name="RecordedSeconds">Total recorded time across takes.</param>
/// <param name="ProposedCount">Proposals waiting for review.</param>
/// <param name="AcceptedCount">Edits the user approved.</param>
/// <param name="RejectedCount">Edits the user refused.</param>
/// <param name="CutSeconds">Source time removed by accepted cuts.</param>
/// <param name="SpeedUpSavingsSeconds">Source time saved by accepted speed-ups.</param>
/// <param name="EstimatedSavedSeconds">CutSeconds + SpeedUpSavingsSeconds: the evening the rough cut gives back.</param>
public readonly record struct ProjectStats(
    int TakeCount,
    double RecordedSeconds,
    int ProposedCount,
    int AcceptedCount,
    int RejectedCount,
    double CutSeconds,
    double SpeedUpSavingsSeconds,
    double EstimatedSavedSeconds)
{
    /// <summary>Computes the stats of a project from its takes and proposals.</summary>
    public static ProjectStats Compute(IEnumerable<TakeMeta> takes, IEnumerable<EditProposal> proposals)
    {
        var takeList = takes.ToList();
        var proposalList = proposals.ToList();

        var recorded = takeList.Sum(t => t.DurationSeconds);
        var proposed = proposalList.Count(p => p.Status == EditStatus.Proposed);
        var accepted = proposalList.Count(p => p.Status == EditStatus.Accepted);
        var rejected = proposalList.Count(p => p.Status == EditStatus.Rejected);

        var acceptedEdits = proposalList.Where(p => p.Status == EditStatus.Accepted).ToList();
        var cutSeconds = acceptedEdits.Where(p => p.Kind == EditKind.Cut).Sum(p => Math.Max(0, p.End - p.Start));
        var speedUpSavings = acceptedEdits
            .Where(p => p.Kind == EditKind.SpeedUp && p.Speed is > 1)
            .Sum(p => Math.Max(0, (p.End - p.Start) * (1 - 1 / p.Speed!.Value)));

        return new ProjectStats(
            takeList.Count,
            Math.Round(recorded, 1),
            proposed,
            accepted,
            rejected,
            Math.Round(cutSeconds, 1),
            Math.Round(speedUpSavings, 1),
            Math.Round(cutSeconds + speedUpSavings, 1));
    }
}
