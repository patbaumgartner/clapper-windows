# ADR-0020: Chapters from slides

- Status: accepted
- Date: 2027-01-01

## Context

A recorded lecture is easier to use with a chapter for every slide. Pressing a key at each one while speaking is a distraction, and nobody wants to type forty
titles afterwards.

## Decision

1. **Look at the picture, not at PowerPoint.** It works for PowerPoint, Marp in a browser, a PDF and imported videos alike. ffmpeg makes two small grey
   pictures per second, and `SlideDetector` compares them.
2. **A slide is new when the old one is gone.** ffmpeg's own scene detection measures how much changes, and a point that appears can change more than a new
   slide with little text. So the detector asks how much of what was drawn on the old slide is missing.
3. **Windows reads the titles.** Its text recognition is part of Windows 10 and 11, works offline and is called through PowerShell, so there is still no
   dependency (ADR-0002). The title is the largest text in the upper part. Without recognition the slides are numbered.
4. **Chapters are suggestions**, like everything else (ADR-0007), with ids of their own (`slide-…`). A new rough cut does not touch them.
5. **It is a separate step**, not part of **Suggest edits**. In a coding tutorial every other window would look like a slide.
6. **Ten seconds at least.** Slides that were only passed get no chapter; YouTube does not accept shorter ones either.

## Consequences

- Positive: two real decks with 60 slides gave exactly the 54 chapters that were expected.
- Negative: a demo between slides can give a chapter or two that nobody needs. They are refused with a click.
- Negative: text recognition makes mistakes, mostly with logos and handwriting. Names can be changed in the list.
