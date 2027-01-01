# ADR-0019: The camera moves, and speech is edited as text

- **Status:** Accepted
- **Date:** 2027-01-01

## Context

A lecture that is recorded instead of given live needs two things the first versions did not have. The person belongs in the picture, but not always in the
same corner: large for the welcome, beside the list, gone when the slide needs the room. And most corrections are about sentences ("sorry, wrong slide"),
which are hard to find on a timeline and easy to find in a text.

## Decision

1. **A place of the camera is an edit like any other** (`EditKind.Camera`): a time range, a look (round, full, hidden) and a region. It can be suggested by
   an agent, accepted, undone and moved on the timeline without new concepts. The latest one to begin wins where two overlap.
2. **"From here on."** In the app the user drags the camera and that counts from the playhead on, until the next placement. Within a second of where a
   placement begins, dragging again corrects it instead of adding a move. Nobody has to know what a keyframe is.
3. **One track for preview and export.** `CameraTrack` works out the whole way in the time of the finished video: a place inside a cut disappears, a move takes
   0.6 seconds, full screen fades in 0.3. The player asks it where the camera is; the export writes the same curve as an ffmpeg expression. A test compares
   the rendered pixels with the track.
4. **Places travel between shapes.** Near an edge stays near that edge, so the same edit works in an upright video.
5. **The round picture is drawn once, at its largest,** and scaled while it is smaller. Full screen is a second layer over the whole length, because cutting
   it into pieces would make ffmpeg hold back every frame until the next piece begins.
6. **Sentences come from the words, not from whisper's segments,** which break anywhere. Full stops and pauses end a sentence; "z.B." and "3. Mai" do not.
7. **Cutting a sentence writes a normal cut.** The pause before it stays and the one after it goes, so the speech keeps its rhythm. At most 0.6 seconds of silence
   after a single sentence go with it: longer silence is often something shown. Bringing a sentence back shrinks or splits whatever cut it, suggestions included.

## Consequences

- Positive: the app, the command line and agents can do the same, with one implementation.
- Positive: filler words that are cut show as struck out inside their sentence, so the text is also a review.
- Negative: the camera stays what it was filmed as. The background is not removed, and nothing follows the face.
- Words whisper got wrong can be corrected since 0.5.0. Only the text changes: a corrected word takes over the time of the one it replaces, so no cut moves.
