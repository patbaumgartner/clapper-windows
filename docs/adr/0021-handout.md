# ADR-0021: A handout to read

- Status: accepted
- Date: 2027-01-01

## Context

Students search, quote and print. A video is bad at all three. Clapper already knows the slides (ADR-0020), what was said, and what was cut.

## Decision

1. **The same edits make the handout.** What is cut from the video is not in the text, and the times are those of the finished video.
2. **What is hidden stays hidden.** Pictures go through the same filter as the export. An area that is hidden within half a second of the picture counts,
   because a picture can be a few frames off.
3. **Pictures are taken shortly before the slide goes**, when every point on it has appeared, from the recording itself, so the camera covers nothing.
4. **One HTML file with the pictures inside.** It opens everywhere, can be uploaded to a course page and prints well, which also gives a PDF. Word or PDF would
   need a library (ADR-0002). The page loads nothing and forbids scripts.
5. **No "made with Clapper"** (ADR-0001).

## Consequences

- Positive: a text to read along, which also helps people who cannot hear the lecture.
- Negative: it is spoken language. Clapper does not rewrite it; an agent can.
- Negative: about 100 KB per slide.
