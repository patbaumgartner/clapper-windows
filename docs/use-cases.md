# Use cases

What Clapper does, and which test shows it. ✅ works and is tested, 🚧 is planned.

## Record

| | Use case | Shown by |
|---|---|---|
| ✅ | Record one monitor, all of them, or a window, with microphone and camera | `RecordingCommandBuilderTests`, `CliEndToEndTests.Record_captures_a_real_take…` |
| ✅ | Full frame rate on 4K screens through the graphics card, with a fallback | `RecordingCommandBuilderTests.The_graphics_card_records…`; measured on a 3840 × 2400 laptop |
| ✅ | Record slides in PowerPoint and in the browser, as a screen or a window | `RecordingCommandBuilderTests.A_window_is…`; by hand with PowerPoint and with Marp in Edge |
| ✅ | If the graphics card delivers no picture, another way takes over right away | `FirstPictureTests` |
| ✅ | A crash costs at most the chunk being written; the take comes back | `CliEndToEndTests.Record_crash_safety…` kills ffmpeg and runs `recover` |
| ✅ | Mark chapters and slips while recording | `MainViewModelTests.Marks_made_while_recording…` |
| ✅ | A recording lands in its project even if you click elsewhere meanwhile | `MainViewModelTests.A_recording_goes_to_the_project…` |
| ✅ | Import a video from any other recorder | `CliEndToEndTests.Add_imports_an_existing_video…` |
| ✅ | Record what the PC plays, without an extra device, in step with the picture | `SystemSoundTests.What_the_computer_plays…` plays a tone and finds it in the take (skipped without a playback device); `SoundTrackWriterTests` |

## Set up

| | Use case | Shown by |
|---|---|---|
| ✅ | One installer for everything on Windows, without administrator rights, and removed cleanly | `installer/test-installer.ps1`, with every change |
| ✅ | The app says what is missing and installs it with a click, or leaves you alone | `MainViewModelTests.Missing_tools…`, `Not_now…` |
| ✅ | A download that was exchanged, broke off or was canceled changes nothing | `ToolInstallerTests` |

## Know what happened

| | Use case | Shown by |
|---|---|---|
| ✅ | Log commands from PowerShell, bash and zsh, in WSL and Git Bash too | `tools/shell/tests` |
| ✅ | Log file and line from VS Code | `tools/vscode-clapper-extension/test` |
| ✅ | Bring those events into the right take, once | `EventIngestTests` |
| ✅ | Never write a secret to disk | `SecretMaskerTests`, the hook tests, `CliEndToEndTests.Log_masks_secrets…` |
| ✅ | Transcribe on your machine, with word times that match the sound | `WhisperTranscriptParserTests`, `SpeechAlignerTests` |
| ✅ | Speak German, French, Japanese or any other language whisper knows | `LanguageTests`; real speech in nine languages, by hand |

## Edit

| | Use case | Shown by |
|---|---|---|
| ✅ | Suggest cuts for filler words, pauses, dead air, doubled words and false starts | `RoughCutEngineTests` |
| ✅ | Speed long builds up instead of cutting them | `RoughCutEngineTests.Build_run_is_sped_up_instead_of_cut` |
| ✅ | Suggest zooms where you clicked | `RoughCutEngineTests.Clicks_in_the_same_place…` |
| ✅ | Accept, refuse and undo, one by one or all at once; decisions survive a new rough cut | `ProjectStoreTests`, `CliEndToEndTests.Accept_all…` |
| ✅ | See each suggestion in the preview before deciding | `Clapper.App/Views/PlayerView`, by hand |
| ✅ | Add your own cut, speed-up, zoom, hidden area, title or chapter | `MainViewModelTests.Verdicts_change…`, `A_new_edit_stays_inside…` |
| ✅ | Move the edges of an edit, or a chapter, on the timeline | `TimelineTests`, `MainViewModelTests.An_edit_cannot_be_moved…` |
| ✅ | Take back any change and do it again | `MainViewModelTests.Every_change_can_be_taken_back…` |
| ✅ | Review by keyboard | `MainViewModelTests.Deciding_by_keyboard…` |

## Lectures

For teachers who record instead of speaking live.

| | Use case | Shown by |
|---|---|---|
| ✅ | Cut filler words and pauses, in the language you speak | `RoughCutEngineTests`, `LanguageTests.Only_what_is_no_word…` |
| ✅ | Read what was said and cut whole sentences, or bring them back | `SentencesTests`, `MainViewModelTests.Sentences_are_cut…`, `CliEndToEndTests.Whole_sentences…` |
| ✅ | Place yourself anywhere in the video, in any size | `CameraViewTests`, `ExportRenderTests.The_camera_moves…` measures the rendered picture |
| ✅ | Move during the video: another place, full screen, hidden | `CameraTrackTests`, `ExportRenderTests.The_camera_takes_the_whole_frame…`, `MainViewModelTests.Moving_the_camera_later…` |
| ✅ | The same placement in an upright video and in several joined takes | `ExportRenderTests.A_camera_in_an_upright_video…`, `JoinedExportTests.Each_take_keeps_its_own_camera` |
| ✅ | A hundred moves and cuts in one video | `ExportRenderTests.A_long_lecture…` |
| ✅ | Correct a word that was misheard, once or everywhere; captions follow, cuts stay | `CorrectionsTests`, `MainViewModelTests.A_misheard_word…`, `CliEndToEndTests.Misheard…` |
| ✅ | Names and terms that were corrected once are heard right in the next lecture | `KnownWordsTests`; “Did not Finish” in real German speech, by hand |
| ✅ | A handout: every slide with what was said to it, without what was cut or hidden | `HandoutTests`, `MainViewModelTests.A_handout_needs…` |
| ✅ | A chapter for every slide by itself, named after its title on Windows | `SlideTests`; 27 of 27 slides in two real decks, by hand |

## Export

| | Use case | Shown by |
|---|---|---|
| ✅ | YouTube, Shorts, LinkedIn, X and GIF from the same edits | `CliEndToEndTests.Export_with_multiple_profiles…`, `ExportRenderTests.Gif_profile…` |
| ✅ | Smooth zooms, hidden areas, titles, logo, camera bubble, soft background | `ExportRenderTests` checks the pixels |
| ✅ | Captions as SRT or VTT, or in the picture, in step with the cuts | `CaptionBuilderTests`, `ExportRenderTests.Burned_captions…` |
| ✅ | Chapters in the file and ready to paste into YouTube | `ChapterFileTests`, `CliEndToEndTests.Export_embeds…` |
| ✅ | Less noise and even loudness | `ExportRenderTests.Burned_captions_and_cleaned_voice…` |
| ✅ | Hundreds of cuts in one video | `ExportRenderTests.Hundreds_of_cuts…` |
| ✅ | Progress, and a cancel that leaves no half file | `ExportRenderTests.Canceling…` |
| ✅ | Join several takes into one video, each with its own edits | `JoinedExportTests`, `TakeJoinTests`, `CliEndToEndTests.Export_joins_all_takes…`, `MainViewModelTests.Several_takes…` |

## Work with an agent

| | Use case | Shown by |
|---|---|---|
| ✅ | Any MCP client can read, look, suggest and export | `McpServerTests` |
| ✅ | Suggestions of an agent appear in the open app | `MainViewModelTests.What_an_agent_changes_on_disk…` |
| ✅ | An agent cannot leave the project folder or overwrite other files | `McpServerTests.An_id_that_leaves_the_store…`, `ExportRenderTests.An_output_path…` |

An agent's work, or anyone's, counts here when a test, a build or a rendered file shows it.
