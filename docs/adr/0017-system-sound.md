# ADR-0017: Record the sound of the PC ourselves and mix it in at the end

- **Status:** Accepted
- **Date:** 2027-01-01

## Context

Demos of videos, games and calls need what the PC plays. ffmpeg cannot record that on Windows: it has no input for the loopback of Windows (WASAPI).
"Stereo Mix" is missing on most PCs, and virtual cables are one more thing to install.

Loopback has a trap: while nothing plays, Windows delivers nothing. Written down as it comes, every pause would vanish and the sound would run ahead of the picture.

## Decision

1. **Windows: a small WASAPI client in the core** (`SystemSoundRecorder`), declared by hand like the other Windows calls. No package
   ([ADR-0002](0002-tech-stack.md)). Windows converts to 48 kHz stereo, so no device format needs code here.
2. **It writes its own file** (`system-sound.pcm`) beside the chunks, and `Finalize` mixes it in. Feeding ffmpeg through a pipe would save that step,
   but then a stuck sound device could stop the picture.
3. **Raw samples without a header.** Nothing has to be closed after a crash, and the 4 GB limit of WAV does not apply. It takes about 700 MB per hour until the take is saved.
4. **The clock decides where sound goes** (`SoundTrackWriter`). Pauses are filled with silence. When the clock of the sound card drifts, single samples are repeated or dropped.
5. **The file starts with the first frame.** ffmpeg prints when each early frame was captured, and the earliest moment counts. Until it is known, sound waits in memory for
   a few seconds. So recovery after a crash needs nothing but the file.
6. **The screen is opened last.** ffmpeg starts every input at zero. Opening a microphone took 1.8 seconds on the test laptop, and the voice was that much too early.
   Now it is 0.06 seconds.
7. **One track in the take.** Preview, transcript and export stay as they are. Both sounds keep their level; a limiter catches what would be too loud together.
8. **The sound never costs the take.** Without a playback device the recording does not start and says why. Later problems end in silence and a warning.
   If mixing fails, the take is saved without the sound and the file is kept.
9. **Linux: one more PulseAudio input** (`@DEFAULT_MONITOR@`), mixed while recording. PulseAudio delivers silence too, so nothing else is needed.
10. **Off by default.** It can contain other people's voices and private notifications.

## Consequences

- Positive: works without setup, and follows when headphones are plugged in.
- Positive: measured against a window that turns white when a tone starts, sound and picture are 20 to 30 ms apart.
- Negative: saving takes longer, because the sound is encoded at the end: about two minutes for an hour.
- Negative: voice and system sound cannot be edited apart afterwards.
- Negative: without headphones the microphone hears the speakers as well.
