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
   A slide chapter remembers until when its slide was shown, because one that was only passed may follow before the next chapter.
4. **A PDF in A4**, because that is what lecturers hand out. Clapper writes one HTML page with the pictures inside and lets the browser of the PC print it, without
   a window. Edge is part of Windows, so there is still no library (ADR-0002). It gets a profile of its own that is deleted afterwards. The page loads nothing
   and forbids scripts. Without a browser the handout is that page, and `--out notes.html` asks for it.
5. **The usual layout on paper:** three slides a page on the left, what was said on the right, and lines for notes in the room that is left. A slide with a lot of
   text takes more room. On the screen the page reads like an article.
6. **No "made with Clapper"** (ADR-0001).

## Consequences

- Positive: a text to read along, which also helps people who cannot hear the lecture.
- Negative: it is spoken language. Clapper does not rewrite it; an agent can.
- Negative: about 100 KB per slide.
