# Nar Htaung Lite — Four-phase implementation roadmap

The owner passed Phase 1 on Android. Phase 2 is implemented for Android and Windows. Its verification results and Android test checklist are in section 4.10. Phase 3 UI changes are implemented. Section 5.8 records verification and the Android acceptance run.

**Target platforms:** Android and Windows (.NET MAUI / Blazor Hybrid).

**Delivery:** Implement and verify each approved phase independently, in sequence. Phase 4 is retained for later review and may be deferred or removed by the owner. The owner controls release version numbers and the decision to distribute each release.

## 1. Goal and scope

Improve daily offline listening, give users control over their playback queue and library, and refine the interface so it feels smooth and consistent on both platforms. Retain the proposed download recovery work as an optional later phase. Keep the application responsive for large libraries and preserve its current lightweight, offline-first character.

| Phase | Deliverable | Depends on |
| --- | --- | --- |
| 1 | Reliable playback, predictable shuffle, repeat modes, real queue display and safe seeking | Existing playback and media notification services |
| 2 | Editable and persistent queue, Favorites, Recently Played and library sorting | Phase 1 playback state and library database migration |
| 3 | UI polish, responsive layout, purposeful motion and smooth transitions | Completed Phase 2 interface and playback queue |
| 4 (provisional) | Recoverable download queue; reuse existing collection sharing for song recovery | Phase 2 data model and stable song identities; owner review after Phase 3 |

### Agreed product decisions

- Android and Windows receive all approved phases.
- Repeat supports Off, All and One; shuffle has a visible, predictable upcoming order and playback history.
- Full queue editing supports Play next, Add to queue, reorder, remove and clear; restore the edited queue, history and position after restarting.
- Favorites is a built-in collection and a Home section, with heart buttons on library tracks and Now Playing.
- Recently Played records a song after 10 seconds of actual listening.
- Sort by title, artist, date added, duration and recently played, ascending or descending; remember sorting selections.
- After Phase 2, dedicate Phase 3 to visual polish, animations and smooth UI transitions.
- Retain Phase 4 provisionally. If approved, restore unfinished downloads as paused, preserving compatible partial progress and collection destinations.
- Use the existing Cloudflare D1 collection sharing feature as the only collection backup mechanism. Store video IDs through the existing optimized sharing schema; recover collections through existing share codes and the normal download/import flow.

### Current baseline

The initial audit passed 110/110 .NET regression checks and 15/15 JavaScript checks. The test suite uses offline fixtures for network behavior, native player substitutes and actual SQLite. Physical Android and Windows playback, permissions, file selection and restart behavior still require device verification.

The code already supports offline audio, collections, device music on Android, lyric caching and timing adjustments, Android and Windows media controls, album artwork, collection sharing, and resumable downloads within the current process. The SQLite catalog currently supports schema version 2. Existing data is migrated from legacy JSON and repairs relocated app-owned file paths.

## 2. Current issues and proposed corrections

| Issue | Evidence / current behavior | Correction | Phase |
| --- | --- | --- | --- |
| Shuffle Previous returns the previous collection row | `PlayerService.PlayPrevious()` uses the original playlist index | Navigate actual session history | 1 |
| Repeat Off still wraps | `NextCore()` uses modulo indexing and `TrackEndedCore()` calls it when repeat one is disabled | Explicit end-of-queue behavior | 1 |
| Queue shows collection order during shuffle | `NowPlaying.razor` copies `Player.Playlist` | Show actual upcoming queue and current track | 1 |
| Seeking can throw from a native player | `PlayerService.Seek()` calls `SeekCore` and publishes notification state without a failure boundary | Handle failure, keep UI and native state consistent | 1 |
| User-edited queue cannot survive process restart | Current preferences store the collection, song path and position | Save session entries, history and options | 2 |
| Download queue and partial identity are in memory | `DownloadService` stores observable entries, callbacks and transfer objects in memory; startup removes owned partials | Durable queue and controlled reconciliation | 4 (provisional) |

The playback issues were found through code inspection. Reproduction on each target platform and new regression cases will establish the corrected behavior.

## 3. Phase 1 — Playback reliability

### 3.1 User experience

The player keeps the selected source context (All music or a custom collection), current track, played history and a concrete upcoming order. The Now Playing queue shows what actually plays next. Opening Home, the library or lyrics does not rebuild the active queue.

Example for a collection containing A, B, C, D and E, with shuffle enabled:

```text
Playback history:  C
Now playing:       A
Up next:           D, B, E

Next -> D          Previous -> A          Previous -> C
```

When the user plays a different song from a library context, start a new session from that context. If they select an upcoming item, advance to that item and preserve a coherent session. For skipped entries, the proposed behavior is to leave unplayed entries available rather than mark them as heard. A different behavior can be selected during review.

### 3.2 Repeat and navigation contract

| Action / state | Repeat Off | Repeat All | Repeat One |
| --- | --- | --- | --- |
| Natural end with upcoming tracks | Advance | Advance | Restart current track |
| Natural end with empty upcoming queue | Stop playback at end | Start a new pass of the source | Restart current track |
| Explicit Next with upcoming tracks | Advance | Advance | Advance, bypassing repeat-one behavior |
| Explicit Next at end | No further track, remain in current stopped/playing state as appropriate | Start a new pass | Proposed: remain on current track |
| Previous with history | Return to previous played entry | Same | Same |
| Previous with no history | Proposed: restart current track | Same | Same |

Repeat mode cycles Off → All → One → Off; icons and accessible labels distinguish all three. With Repeat Off, reaching the last track preserves its identity and completed position, stops progress updates and updates the media notification to a paused/stopped state. Pressing Play after natural completion starts that track from the beginning. A single-track session follows the same mode rules.

### 3.3 Queue engine design

Keep `PlayerService` as the owner of playback commands, native player lifetime and notification state. Add explicit session state to represent a source, history, current entry and upcoming entries. Each entry needs a unique queue-entry identity and a stable `Song.Id`, allowing planned duplicate occurrences in Phase 2 while keeping queue row keys reliable.

```text
Home / Collection / Now Playing / Media notification
                         |
                         v
                    PlayerService
                         |
     source context, history, current, upcoming, repeat, shuffle
                         |
                         v
       Android / Windows native audio and media controls
```

- Generate shuffled upcoming order once per pass; selecting a song first excludes its current occurrence from the remaining order. Avoid immediately repeating the just-completed track at the start of a fresh shuffled pass when alternatives exist.
- Use the explicit upcoming list for natural completion and Next. Previous uses the session history. When stepping backward, retain the displaced current entry for forward navigation.
- Turning shuffle on rearranges only upcoming entries. Turning it off returns remaining automatically generated entries to source order. In Phase 2, manually placed entries remain explicitly ordered; their behavior will need defined handling when shuffle changes.
- Preserve the current song through library refreshes if still available. Reconcile missing/deleted song IDs in history and upcoming entries. A source collection deletion falls back to a valid source using existing collection-deletion behavior, with an appropriate queue reconciliation.
- Maintain UI-thread serialization for state transitions and native commands. Ignore callbacks belonging to stale native player instances after a song change.
- Update notifications from the same committed playback state used by the UI. No separate notification-only queue.
- Keep session operations deterministic enough to test with a supplied seeded random source or fixed permutation. Keep production randomness independent from persistence and catalog identity.

### 3.4 Safe playback and seeking

- Validate requested positions, decoder readiness, finite duration and seek capability. Clamp to valid limits.
- Catch native seek, interruption and decoder errors at the player boundary. On failure, show an actionable inline message, reconcile position and notification state, and keep all future controls usable.
- Retain asynchronous decoder support on Windows, including delayed duration and pending resume position. Do not seek before the native player reports readiness.
- Handle rapid Next/Previous, double taps, media-key events and callbacks from disposed players without publishing stale song/position state.
- Retain existing Android audio-focus and output-disconnection behavior, Windows playback focus and media commands, lyrics highlighting, and tap-to-seek interactions.

### 3.5 UI and file areas

| Area | Expected implementation |
| --- | --- |
| `MusicPlayer/Services/PlayerService.cs` | Explicit repeat state, session ordering, history, boundary behavior, safe seek and library reconciliation |
| `MusicPlayer/Components/Shared/NowPlaying.razor` | Actual queue list, current/upcoming presentation, distinct repeat modes and accessible state |
| `MusicPlayer/Components/Layout/ProgressBar.razor` | Consistent seek result and disabled/unavailable state |
| `MusicPlayer/Components/Pages/Player.razor*` | Keep existing player entry points and behavior aligned with shared service |
| `MusicPlayer/Platforms/Android/*Playback*`, `*Media*` | Verify native lifecycle, audio focus and notification consistency |
| `MusicPlayer/Platforms/Windows/*TrackAudioPlayer*`, `*PlaybackFocus*`, `*MediaNotification*` | Verify seek readiness, transport commands and notifications |
| `tests/DownloadLogic.Tests/PlaybackRegression.cs` | New session/repeat/history/error scenarios |

Use current theme and existing `AppIcon`, `TrackRow`, dialog and virtual-list patterns. Show an empty queue state when there is no next track. Avoid regenerating the queue on every progress timer tick.

### 3.6 Phase 1 implementation sequence

1. Add regression scenarios that expose incorrect shuffle history, repeat boundaries, queue ordering and seek failure.
2. Model explicit queue/session state and migrate `PlayerService` navigation to it while preserving existing public entry points.
3. Implement three repeat modes and native-safe end-of-track / seek transitions.
4. Update queue and repeat controls; verify keyboard and screen-reader labels.
5. Run the full .NET and JavaScript baseline, build both platforms, and manually verify the matrix below.

### 3.7 Phase 1 acceptance criteria

- [ ] Normal playback respects selected source context and its order.
- [ ] Shuffle plays every eligible item once per pass before Repeat All regenerates a pass, with no immediate repeat when alternatives exist.
- [ ] Previous and Next traverse history accurately after shuffle, including multiple backward and forward actions.
- [ ] On-screen upcoming order matches the next explicit and natural transitions; repeat one is clearly indicated as a natural-end exception.
- [ ] Repeat Off stops after final item, Repeat All wraps, Repeat One repeats; test empty and single-item queues.
- [ ] Manual Next is available when Repeat One is active and the upcoming queue is nonempty.
- [ ] Deleting active/current/upcoming tracks or the source collection reconciles safely.
- [ ] Seeking under native error, unavailable duration, pause, rapid skips and delayed readiness cannot crash the interface or leave stale notifications.
- [ ] Android notification actions and Windows media controls use the same session transitions; headphone removal and focus loss remain correct.
- [ ] Lyrics still follow playback position and seek correctly in both directions.

### 3.8 Phase 1 verification handoff

| Check | Result |
| --- | --- |
| Full .NET regression suite | 113/113 passed. Coverage includes queue order and history, collection edits and deletion, all three repeat modes, native completion callbacks, failed seeks and media actions. |
| JavaScript regression suites | 15/15 passed across lyrics scrolling, sharing and website release preparation. |
| Debug builds | Android, Windows x64 and the UI preview built successfully. |
| Interactive queue controls | Exercised the repeat cycle, shuffle, displayed next song, Previous and queue row selection in an isolated Edge instance against the UI preview. |
| Native Windows playback | The production player and Windows decoder played a silent WAV, sought, paused, resumed, stopped on natural completion and replayed from the start. |
| Physical-device checks | The owner tested Phase 1 on Android and reported a pass. The report covered the phase as a whole. The automated environment exercised audio focus, output disconnection and media commands with platform substitutes. |

At the first track, Previous restarts the current track. At the last track, explicit Next stays on that track in Repeat Off and Repeat One. Selecting an upcoming row leaves the skipped entries available. Session editing and persistence belong to Phase 2.

The verification builds reported the existing NuGet warning NU1903 for Microsoft.Extensions.Validation 10.0.0. Windows also reported that its configured signing certificate was unavailable.

## 4. Phase 2 — Listening experience

### 4.1 Full queue editing and session recovery

Add context actions to library rows and Now Playing. Keep drag interactions inside queue editing and expose equivalent keyboard-accessible move-up/down actions on Windows. Use touch-compatible drag or existing gesture infrastructure on Android.

| Action | Expected result |
| --- | --- |
| Play next | Insert a new occurrence immediately after the current track |
| Add to queue | Place the song after the manually queued songs at the front, before the remaining source tracks. With A playing and B, C, D upcoming, adding E and then F gives E, F, B, C, D. |
| Reorder | Move a specific occurrence to its chosen position |
| Remove | Remove only that occurrence |
| Clear upcoming | Remove all pending occurrences; the current track continues |
| Open source collection | Navigation alone leaves playback untouched |
| Play a new source | Create a new session and replace the previous upcoming order |

Listeners can enqueue the same song more than once. Entries must remain distinct even when identical song IDs occur. For multiple Play next actions, a newer individual action goes directly after current; if a batch action is added later, retain its displayed batch order. On an empty player, Add to queue/Play next selects a playable entry in a paused state rather than surprising the user with audio. Explicitly playing a track starts it. Clear upcoming stops automatic advance at the end of the current song with Repeat Off; with Repeat All it should not silently repopulate the cleared list until the user explicitly plays a source or changes the repeat behavior.

Save the active session with ordered upcoming entries, playback history and current entry, source collection identity, shuffle enabled, repeat mode, position and completed-state information. Restore paused on app launch and expose the restored queue before user presses Play. Reconcile missing song IDs and invalid source references using the current library. A persistent entry uses `Song.Id` rather than a file path. Keep position writes bounded (for example, every few seconds while playing and on pause/seek/track change) and serialize snapshot updates to avoid older writes overwriting more recent state.

### 4.2 Favorites

- Add a toggle accessible from Now Playing and library track actions, showing selected state through icon and accessible label. Failed writes restore the visible state and explain the failure.
- Add a built-in Favorites collection using a stable virtual identity, similar to All music. It cannot be renamed/deleted like a custom collection.
- Show a compact Home Favorites shelf with a View all action. Recommended initial shelf size: six tracks, with the most recently liked first.
- The built-in collection contains all starred playable songs, including synced local audio and app downloads. Removing a Favorite changes favorite membership; it does not delete a song or remove it from custom collections.
- Playing directly from Favorites creates a session scoped to the favorite snapshot; user edits to favorite membership reconcile the session if its source is Favorites. Deleting a song removes its favorite record transactionally.
- The feature works offline and requires no account.

### 4.3 Recently Played

Record a listening event after ten accumulated seconds of active playback for the current occurrence. Count actual elapsed playing time; seeking forward, buffering, pause and focus interruption do not count. Use monotonic elapsed timing for threshold measurement, then store UTC timestamp for ordering. Mark each occurrence once when it reaches the threshold; repeated plays can update the same song's last-played value. When a song is replayed later, it moves to the top. Do not include download completion or preview-only interactions.

- A song shorter than ten seconds is excluded under the agreed threshold unless the owner approves a separate short-track rule.
- Store a per-song last-played timestamp and optionally a play count if needed by UI. A full listening-event ledger is unnecessary for the agreed feature. Maintain recent history separately from the queue's navigation history.
- Show unique songs in descending last-played order with a compact Home shelf and a full list view. Recommended shelf size: six tracks; proposed full-list bound: 100 most recent songs. The timestamp remains available for library sorting.
- Deleted songs must disappear from history; offline behavior and restart persistence are required. An optional Clear recently played action can clear timestamps and refresh affected lists after confirmation.

### 4.4 Sorting and filtering

| Sort key | Data source | Proposed order details |
| --- | --- | --- |
| Title | `Song.Title` | Locale-aware alphabetical ordering; stable song ID tie breaker |
| Artist | `Song.Author` | Locale-aware order, unknown/empty artists last |
| Date added | `AddedAtUtcTicks` | Default newest first, preserving existing behavior |
| Duration | Song duration in milliseconds | Unknown duration last in either direction |
| Recently played | Last-played UTC ticks | Never played last in either direction |

Support ascending and descending controls on Home's full library, All music and custom collection lists, with the current filter applied before sorting. Save sort key/direction locally per view or collection; default date added descending. Use existing `Virtualize` lists, stable ordering and selection IDs so selecting all continues to apply to the full filtered set. Sorting a display does not reorder the active playback session. When the user explicitly starts playback from a sorted list, use that displayed source order as the new queue (reviewable proposal). Preserve search, batch selection, deletion confirmation and collection creation behavior.

### 4.5 Duration acquisition

The library stores a known track duration in milliseconds. Older songs can be played and sorted while the app fills in missing durations.

- Populate duration from validated source metadata when saving new downloads and from platform metadata during Android device sync where available.
- Backfill older app-owned downloads from local file metadata with bounded background work. Never decode or load entire audio payloads into memory just to sort.
- Populate missing duration when native playback reports a valid value. Only positive finite durations count as known. Zero represents an unavailable duration.
- Keep data acquisition asynchronous, cancellable where applicable and bounded so it does not block app startup or UI. Throttle catalog refreshes from bulk backfill.
- Verify Windows uses appropriate file/metadata access for the same field and respects decoder readiness.

### 4.6 Persistence and schema migration

SQLite schema version 3 adds three integer columns to `Songs`. `FavoriteAt` and `LastPlayedAt` store UTC ticks. `DurationMs` stores milliseconds. Zero represents an unset value in all three fields. The migration creates these columns and the session table within one transaction. Existing song IDs, files and collection memberships carry forward.

| Saved state | How the app uses it |
| --- | --- |
| Playback session | A single row contains the source ID, sort and filter, current occurrence, ordered history and upcoming occurrences, shuffle, repeat and next repeat pass. Occurrence IDs distinguish duplicates. Stable song IDs reconnect entries to the library after restart. |
| Playback position | Small updates write position and completion during playback at roughly five-second intervals and on player actions. The app also checkpoints when its window stops. A sudden process kill can lose the latest few seconds. |
| Session recovery | The player opens paused. It discards missing entries and uses the older resume preferences if a usable session is unavailable. |
| Favorites and history | Song timestamps support Home shelves, Favorites and the 100 most recently played distinct songs. |
| Sort settings | The existing SQLite metadata table stores key and direction for each library view or collection. |

The agreed scope is playback queue reordering and library sorting. Permanent drag-to-reorder or rename of custom collections was previously recommended but has not yet been explicitly agreed for these three phases. If approved, collection ordering needs a `CollectionSongs` position field and migration that assigns existing order, plus a transactional rename method handling normalized-name uniqueness. Record that choice before adding it to implementation scope.

### 4.7 Phase 2 UI placement

```text
HOME                     COLLECTIONS               NOW PLAYING
Favorites  · View all    All music                  [album artwork]
Recently played          Favorites                  Song title   [heart]
Fresh in library         User collections           Artist
All tracks  [Sort]                                  [transport controls]
[Filter]                                            [queue]
                                                    Now playing
                                                    Up next [Clear]
                                                    Row [drag] [remove]
```

Keep the existing bottom navigation and theme. Make shelves horizontally scrollable or compact on Android and responsive on Windows. A track action menu is preferable to squeezing several controls into every narrow mobile row. Preserve selection mode as a dedicated state where batch selection is unambiguous. Announce successful queue/favorite actions through concise feedback and accessible status messages. Provide empty Favorites, recent history and queue states with meaningful actions.

### 4.8 Affected code and implementation order

| Area | Expected implementation |
| --- | --- |
| `PlayerService.cs`, session model | Manual queue commands, occurrence identities, session snapshot/recovery, listening threshold |
| `LibraryDatabase.cs` and partial database files | Transactional migration, favorites/history/duration/session and preferences |
| `LibraryService.cs`, collection and deletion partials | Catalog mutations, built-in source resolution, change events and deletion cleanup |
| `Song.cs`, `MusicCollection.cs`, `LocalAudioTrack.cs` | Required metadata and identity changes |
| `LocalMusicSyncService.cs`, platform local audio source, `AudioFileMetadata.cs`, `DownloadService.cs` | Duration capture/backfill through existing normal entry points |
| `Home.razor`, `Home.razor.cs`, `Album.razor`, `CollectionShelf.razor` | Favorites/Recent shelves, built-in collection and sort UI |
| `TrackRow.razor`, `NowPlaying.razor`, `AppIcon.razor`, CSS/gesture scripts | Row menu, heart, queue edit controls, accessibility and responsive layout |
| `tests/DownloadLogic.Tests` and `tools/UiPreview` | Regression coverage and fixture-driven layout and interaction checks |

1. Introduce transactional schema migration and backward-compatible catalog reads, with migration and rollback tests.
2. Add durable queue entries and persistence/reconciliation, then manual queue commands and UI.
3. Add Favorites persistence, virtual source and both access points.
4. Add listening threshold and recent view, with monotonic timer tests and restart coverage.
5. Add duration acquisition and backfill, followed by reusable filtering/sorting and saved preferences.
6. Verify existing collection behavior, downloads, sharing, lyrics, accessibility and large-library performance. Build and test both platforms.

### 4.9 Phase 2 acceptance criteria

- [x] Play next, Add to queue, reorder, remove and clear affect the correct queue occurrence and never mutate a saved collection or delete source audio.
- [x] Duplicate queue occurrences remain independently selectable and movable.
- [x] A restarted app restores valid history, current track, upcoming order, position, repeat and shuffle. Resume remains user initiated.
- [x] Favorite toggles remain consistent across Home, Favorites and Now Playing, including deletion, offline restart and failed database writes.
- [x] A song enters recent history at ten actual playing seconds, excluding seeks/pauses; replay moves it to the top and timestamps survive restart.
- [x] Home and collection lists support all five keys and both directions, with deterministic unknown/tie behavior; filtering and selection still work.
- [x] Existing tracks without duration remain usable while backfill runs; newly downloaded duration and native duration updates become sortable.
- [x] Upgrade from existing schema and legacy JSON preserves songs, files, IDs, collections, covers and lyric matching. Failure rolls back without resetting data.
- [x] Large catalog remains responsive for 100, 500 and 1,000 tracks and progress callbacks do not trigger full catalog writes or renders.

### 4.10 Phase 2 verification and Android handoff

| Check | Result |
| --- | --- |
| .NET regression suite | 117 checks passed. Coverage includes queue additions playing in tap order across restart, Next and natural track completion. It also covers the schema upgrade with a forced rollback and retry, failed favorite writes, duration backfill, listening time and recovery of a manually edited session. |
| JavaScript suites | 15 checks passed for lyrics scrolling, sharing and release preparation. |
| Android and Windows | Both debug targets and the Blazor UI preview built. Windows native playback played a local silent WAV long enough to qualify for Recently Played. A second process reopened the same SQLite library and verified the paused position, duplicated queue entries across current and upcoming, favorite, recent history and Previous. |
| UI interaction | At phone width, the preview accepted touch dragging, move buttons, remove, clear, enqueue actions, favorite and sort changes. The 1,000-song Home fixture mounted 17 track rows at the tested viewport and found track 0999 through the filter. |
| Device coverage | No Android device was attached during Phase 2 verification. Touch input was exercised in the browser preview. Physical Android playback, backgrounding and relaunch remain for the owner to check. |
| Build environment | The build reported NU1903 for Microsoft.Extensions.Validation 10.0.0. Windows also reported the configured package-signing certificate was unavailable. |

The [standalone Android debug APK](../artifacts/Nar-Htaung-Lite-Phase-2-Debug.apk) uses the Phase 1 debug package ID, `com.companyname.musicplayer.debug`. The APK contains the app assemblies for arm64-v8a and x86_64. Android SDK signature verification passed.

**Android acceptance run**

1. Install the signed Phase 2 debug APK over the Phase 1 debug app. Check that existing tracks and saved collections still appear.
2. Start A with B, C and D upcoming. Use **Add to queue** on E, then F. Open Now Playing → queue and check for E, F, B, C, D. Press **Next** to hear E. While E plays, use **Play next** on F to add a second copy. Move one copy, remove the other and confirm the source collection still contains its original tracks.
3. Leave a few songs queued. Turn on shuffle and Repeat All, skip one song to create history, seek and pause. Close and reopen the app. Check the current song, paused position, upcoming order and modes. Press Previous and verify the song you skipped from.
4. Heart a song on Home. Open Home → Favorites → View all, then Collections → Favorites. Check both show the same song. Remove the heart in Now Playing and check both views again.
5. Play a previously unheard track for five seconds, pause it, then listen for another five seconds. It should appear in Recently played. On another unheard track, seek forward and immediately skip. That track should stay out of the list.
6. On Home and inside a collection, try title, artist, date added, duration and recently played in both directions. Give the two views different settings, filter for a song, play it and reopen the views. Check that each view remembers its own setting.
7. With Repeat All on, clear upcoming. Let the current track finish. Playback should stop at the end with the queue empty.

## 5. Phase 3 — UI enhancement and smooth interactions

### 5.1 Goal and design direction

Polish the completed Phase 1 and Phase 2 experience into a cohesive, responsive music player. Use motion to clarify navigation, state changes and direct manipulation. Keep listening, search and queue controls fast during active playback, download progress and lyric scrolling. Preserve the current visual identity as the starting point; visual explorations should be reviewed against the actual application before final styling is chosen.

Current code already includes a Now Playing entrance animation, rotating record artwork, equalizer indicators, hover/press transitions, animated loading and progress states, horizontal carousels, virtualization and a reduced-motion stylesheet. Audit these existing patterns and refine or consolidate them where worthwhile.

### 5.2 Screen and transition scope

| Area | Proposed enhancement | Desired experience |
| --- | --- | --- |
| Bottom navigation / page content | Subtle page transition, active icon/label feedback, consistent scroll handling | Switching tabs feels immediate and stable; the mini-player remains visually anchored |
| Mini-player and Now Playing | Coordinated expand/collapse motion, artwork continuity, natural slide/fade, optional swipe-to-dismiss after testing | Opening and closing feels like one continuous interaction |
| Queue sheet and dialogs | Consistent enter/exit, backdrop and focus restoration; gesture-aware movement where appropriate | Queue and modal surfaces have clear depth and can be dismissed safely |
| Play/Pause, Shuffle, Repeat, Favorite | Short state-change feedback and clear pressed/toggled states | Controls react immediately to input and remain understandable without motion |
| Track changes and artwork | Stable artwork frame, brief transition between loaded covers, title/artist update without layout shift | No flashing blank covers or shifting controls during rapid skips |
| Favorites / Recently Played / Collections | Consistent shelf spacing, card sizing, empty states, responsive grids and selected/hover states | New Phase 2 views feel integrated with the original interface |
| Track and queue lists | Predictable drag feedback, drop indicators, smooth reorder, clear swipe/long-press feedback where applicable | Users understand which item moves and where it will land |
| Search, loading and errors | Stable skeleton/progress placement and unobtrusive feedback for asynchronous results or retries | Content appears without jumping while still preserving quick response |
| Lyrics | Smooth line highlight and scrolling, stable expansion/collapse, direct tap-to-seek | Lyrics stay accurately synced and do not sacrifice scroll performance |
| Downloads and progress | Smooth progress fill at bounded update rates; clear paused, error and saved states | Frequent updates remain readable while playback and scrolling continue |

### 5.3 Motion and interaction guidelines

- Proposed starting timings for review: 100–160 ms for press/heart/toggle feedback, 160–240 ms for small surface transitions, and 220–320 ms for player or sheet transitions. Adjust after inspecting motion on both platforms. Input feedback starts immediately.
- Share a small set of duration and easing tokens across the existing stylesheet. Prefer transform and opacity animation for movement and fades. Preserve stable dimensions for virtualized rows, artwork and progress surfaces.
- Enter/exit animations must support rapid repeated navigation, interrupted gestures, Escape/back actions and page disposal. Complete state changes without waiting indefinitely for animation events. Remove stale gesture handlers and animation timers when components are disposed.
- Coordinate mini-player, Now Playing, lyrics and queue sheet transitions so only the appropriate surface receives input/focus at a given time. Restore focus to the trigger on dismissal and retain the existing playback session throughout.
- Keep drag interactions responsive to touch, mouse and keyboard alternatives. Prevent drag, scroll and tap handlers from competing; allow the user to cancel without mutating the queue.
- Respect system reduced-motion preferences through the existing CSS media query and any relevant JavaScript/native animation path. Retain equivalent immediate state feedback and navigation.
- Limit decorative continuous animations to visible, relevant elements; pause hidden/off-screen activity. Avoid transition effects that trigger expensive layout or paint on every playback tick, download update or lyrics line change.

### 5.4 UI consistency and responsiveness

Review the complete app on Android and Windows, including light and dark themes. Refine typography hierarchy, alignment, spacing, icon sizes, button states, color contrast and empty/loading/error behavior using the existing shared components. Ensure long Burmese and English song titles, artist names and collection names fit appropriately, with full text available in relevant detail views and accessible labels.

Check narrow mobile screens, bottom navigation and device insets, landscape where supported, desktop window resizing, keyboard focus, hover/press behavior, and touch targets. Maintain the existing utility and information density of track lists. Changes to the navigation structure or branding are reviewable proposals and require a concrete design decision; they are outside the initial polish scope unless selected.

### 5.5 Performance and verification approach

Use `tools/UiPreview` to inspect representative screens and large-library fixtures. Use existing playback diagnostics for disc motion and lyrics performance, and existing automated regression checks for functional behavior. Compare before/after recordings or frame timings for tab switching, player expand/collapse, track skips, queue reorder and long-list scrolling while playback and downloads are active. Aim for smooth frame delivery at the device refresh rate, generally 60 fps on capable devices, without introducing significant regression on lower-powered devices. Measure on real Android and Windows hardware where available; record any unverified device cases.

Avoid animation-driven service/database writes, broad list rerenders or expensive per-frame .NET/JavaScript interop. Preserve current progress coalescing, list virtualization, artwork caching and synchronized lyrics performance. Test rapid input and lifecycle interruption, including switching tabs mid-transition, backgrounding the app, changing theme and resizing the window.

### 5.6 Affected areas and implementation sequence

| Area | Expected implementation |
| --- | --- |
| `MusicPlayer/wwwroot/app.css` and `lyrics.css` | Shared motion tokens, responsive design and component state styling; reduced-motion support |
| `Components/Layout/MainLayout.razor`, `NavMenu.razor`, `PlayerOverlay.razor`, `ProgressBar.razor` | Navigation, mini-player continuity and responsive progress feedback |
| `Components/Shared/NowPlaying.razor`, `AppDialog.razor`, `TrackRow.razor`, `TrackArtwork.razor`, `CollectionShelf.razor` | Player, dialogs, cards, rows and queue interactions |
| `Components/Pages/Home.razor`, `Album.razor`, `Search`, `Downloads.razor` | Screen-level layout and consistency, including newly added Phase 2 views |
| `wwwroot/collection-gestures.js`, `pull-to-refresh.js`, `dialogs.js`, `lyrics.js` | Reuse existing gesture/lifecycle infrastructure and refine only where needed |
| `tools/UiPreview`, `tools/PlaybackDiagnostics`, regression fixtures | Visual review, motion/performance checks and interaction verification |

1. Capture the completed Phase 2 interface and representative interaction performance on both platforms. Identify the specific UI inconsistencies and rough transitions.
2. Review proposed visual changes and motion examples, including the mini-player, Now Playing, library and queue sheet. Agree on the direction before broad styling changes.
3. Establish shared styling and motion defaults, polish navigation and player/sheet transitions, then refine track controls, shelves and queue editing.
4. Improve loading, progress, artwork and lyrics interactions. Verify reduced-motion, focus, gestures and responsiveness.
5. Compare performance against the baseline, resolve visual and interaction regressions, run existing suites and build both platforms.

### 5.7 Phase 3 acceptance criteria

- [ ] Switching tabs, expanding/collapsing Now Playing, opening/closing dialogs and toggling the queue sheet are smooth, consistent and responsive to rapid input.
- [ ] Playback continues without unintended pause, restart, queue rebuild or audio interruption during any UI transition.
- [x] Track controls immediately convey state; queue reorder and selection are clear and usable by touch and keyboard.
- [ ] Artwork, shelves, track rows and loading states remain stable under asynchronous updates, long titles and fast skips.
- [ ] Light/dark themes, reduced motion, keyboard navigation, focus restoration and screen-reader labels work on both platforms.
- [ ] Narrow Android screens and resized Windows windows retain accessible controls and coherent spacing.
- [ ] Large-library scrolling, lyric sync, player progress and concurrent download updates remain responsive; performance checks show no significant regression against Phase 2.
- [x] Existing application regression tests pass, platform builds succeed where available, and physical-device verification outcomes are recorded.

### 5.8 Phase 3 verification and Android handoff

**What changed**

- The header stays pinned while content scrolls. Tabs, button presses, artwork changes and player transitions use shared durations of 130, 180 and 240 ms. System reduced motion disables these animations.
- On a phone, Now Playing stacks artwork above the title and controls. In landscape and on larger windows, artwork sits beside the controls. Lyrics remain reachable below the player.
- The queue opens from the bottom on phones and from the side on wide windows. Dragging identifies the destination row and scrolls near the edges. Move up and Move down remain available to keyboard and touch users. A canceled drag preserves the order.
- Escape, Back and a tap on the queue backdrop dismiss the top layer. Closing the player returns focus to the originating track or mini-player when available. Switching tabs quickly also cleans up collection gestures, including when the user leaves during setup.
- Progress fills, loading placeholders and decoded artwork retain their space as values change. The library and queue continue to render only rows near the viewport.

**Verification**

| Check | Result |
| --- | --- |
| Regression suites | 117/117 .NET checks and 19/19 JavaScript tests passed. Includes queue order, playback, session restore, lyric following, interrupted exits and leaving Collections during gesture setup. |
| Responsive and keyboard checks | Passed at 320 and 390 px portrait, 844 × 390 landscape and 1280 × 800 desktop. Exercised both themes, reduced motion, queue focus containment, dismissal, focus return and repeated tab switches. Phone checks also verified the pinned header, equal collection card heights and a long Burmese title at 320 px. |
| Queue gestures | Browser touch input verified both completed and canceled drags. Move buttons changed the intended occurrence. Closing the queue kept the current track active. |
| Large fixtures | A 1,000-song library rendered fewer than 100 track rows. The 500-download view scrolled while progress updated. The SQLite regression fixtures reloaded 100, 500 and 1,000 songs in 51, 275 and 520 ms on this host. |
| Frame timing | In the same 60 Hz Edge preview, the 95th-percentile frame interval was 17 ms both before and after for tab/player/queue actions, download scrolling and full lyrics. Neither run recorded a frame interval over 50 ms in those samples. |
| Artwork and lyrics diagnostics | Over four seconds of simulated playback, the record advanced through 20 position updates with zero animation resets or artwork mutations. Full lyrics processed 20 updates across 400 lines with zero text mutations. Tapping a line moved the playhead. |
| Windows | Debug build passed. A separate native WebView2 host verified the shared player layout, queue editing, dismissal and focus return against the local fixture. Windows package signing still requires the project's certificate. |
| Android | Standalone debug APK for ARM64 and x86-64. The Android SDK verified v2 and v3 signatures, and the packaged UI assets matched the tested sources. No Android target was connected. Physical playback, system Back, app backgrounding and TalkBack are pending device acceptance. |
| Build advisory | The build reports NU1903 for the existing Microsoft.Extensions.Validation 10.0.0 dependency. |

**Android acceptance run**

1. Install the [Phase 3 debug APK](../artifacts/Nar-Htaung-Lite-Phase-3-Icons-Debug.apk). Play a local song from All music. Minimize and reopen the player several times. Listen for a skip or restart and check that elapsed time continues.
2. Open the queue, move one song, then start a second drag and cancel it. Tap the backdrop to close. Reopen it and press Android Back once. The player should still be open. Press Back again to return to the library.
3. While A plays with B, C and D upcoming, use Add to queue on E, then F. The queue should show E, F, B, C, D. Skip once and confirm E plays.
4. Open synced lyrics, tap a line, scroll manually, and tap Follow song. Rotate the phone, switch apps and return. Check the current song and playhead.
5. Scroll the library, switch tabs quickly, then switch themes. Check the pinned header and the matching Favorites and All music cards. With Android Remove animations enabled, repeat the player and queue checks. With TalkBack enabled, check the labels on transport and queue controls.
6. In All music, tap **Sort by**, select **Title**, then tap **A to Z** to reverse the order. Reopen the picker to see the selected checkmark. Open Favorites and look for **Date favorited**. Press Back with the picker open to return to the same list.
7. Play a track, return to Home, and press Android Back. The themed **Keep the music going?** prompt should open. Choose **Stay here** to keep Home visible. Open the prompt again, choose **Minimize**, and listen while the app is in the background. Repeat while paused to verify it stays paused.

[Sort picker](../artifacts/phase3/dialogs/sort-dark.png) · [Minimize prompt](../artifacts/phase3/icons/headphones-dark.png) · [Bottom navigation](../artifacts/phase3/icons/navigation-dark.png) · [Phone player](../artifacts/phase3/after-player.png) · [Phone queue](../artifacts/phase3/after-queue.png) · [Wide player](../artifacts/phase3/after-desktop.png) · [Before timing](../artifacts/phase3/before-frames.json) · [After timing](../artifacts/phase3/after-frames.json)

## 6. Phase 4 — Data reliability (provisional)

**Review gate:** The owner is considering removing this phase. Keep its requirements for future review and obtain a decision after Phase 3 before beginning any Phase 4 implementation.

### 6.1 Persistent download queue (local device only)

Durably store unfinished tasks at enqueue and update state at meaningful transitions such as pause, retry, cancel, metadata resolution, partial checkpoint and final save. Restore tasks as paused on launch, without launching network transfers or requesting notification permissions solely because the app reopened. Preserve original FIFO order, selected collections, progress and available metadata. Controls continue to work for individual and whole-queue operations.

| Persisted field | Purpose |
| --- | --- |
| Stable task ID and FIFO position | Maintain identity and original order across restarts |
| Video/source ID and basic track details | Resolve or display the task, deduplicate against library |
| Destination collection IDs | Preserve requested membership |
| State and retry/error information | Recover task and report real failure |
| Managed relative partial filename | Locate app-owned bytes without trusting arbitrary absolute paths |
| Verified stream identity, expected length, checkpoint | Safely determine whether range resume is compatible |
| Shared collection provenance/receipt state | Preserve the first-new-song credit flow across restarts |

Never persist ephemeral signed stream URLs, access tokens or callback delegates. On Resume, use the existing source-resolution path to obtain a fresh stream; compare persisted identity and actual partial length to the new response. Continue range transfer only when compatible. A changed stream or invalid partial restarts the transfer from zero with clear feedback. Keep audio quality selection and denied-request behavior as they exist today.

### 6.2 Download state and recovery

```text
Enqueue -> Waiting -> Resolving -> Downloading -> Finalizing -> Saved
                 |          |          |             |
                 +----------+----------+--------> Failed (retryable where allowed)
                            |
                            +----> Paused -> Resume -> Resolving
                            |
                            +----> Cancelled -> discard owned partial

Cold start: unfinished active/waiting items -> Paused
            saved task with matching catalog song -> reconcile as complete
            invalid/absent partial -> Paused at 0 bytes
```

- Use actual file length and compatible stream identity to recover progress. Checkpoint metadata must never claim more bytes than safely available. Handle a crash during stream truncation, checkpoint write or file flush.
- On startup, load queue records before cleaning partials. Remove only abandoned files belonging to this application's managed partial directory and format, after protecting referenced valid partials. Reject invalid paths and never follow arbitrary user-provided paths or links.
- Reconcile any task whose audio was already committed to the library before a crash. Reuse existing video IDs, apply surviving collection destinations idempotently and avoid duplicate audio. Missing/deleted destination collections are skipped with feedback; do not recreate them silently.
- Cancel commits a non-resumable state before cleanup. A crash during cleanup must still result in a cancelled task on next launch. A repeated cancel/resume must be safe.
- Preserve the current rule that final save completes safely before conflicting pause/cancel actions become available.
- Keep sharing download credit server-side idempotent and persist minimal receipt provenance so completion after a restart can still count once. Preserve public/unlisted semantics and guest download access; review existing receipt API contract before migration.
- Maintain Android foreground service, notification actions and platform timeout behavior. Restored paused tasks only participate in active foreground work after explicit resume; Windows UI and system behavior use the same durable queue model.
- Proposed: retain failed tasks with a visible Retry action across restart, while completed/cancelled history can follow current Clear finished behavior. A failed task should not auto-retry on launch.

### 6.3 Collection backup using existing sharing

The owner chose to reuse the current sharing feature as the only cloud collection backup mechanism. The existing Cloudflare Worker and D1 schema already store deduplicated YouTube video IDs with ordered collection membership. The video ID is sufficient to identify a track and request its available metadata through the current application flow. Collection names, codes, ownership, ordering and receipt counts continue to use the existing sharing schema.

The existing workflow doubles as a manual collection backup:

```text
On the source device
  Collections -> hold a collection -> Share collection -> retain its code
  Keep the share unlisted for personal recovery if desired
  Update the shared song list through the existing sharing controls

On another device
  Search -> paste the existing share code -> preview available tracks
  Select tracks -> use the existing collection import/download action
  Reuse matching saved video IDs and add selected collection membership
```

- Creating or updating a share uses the existing account and owner authorization flow. Guests can resolve codes using the current behavior. An unlisted code remains accessible to anyone who has it.
- D1 continues storing numeric song identities associated with unique video IDs and collection membership positions. No additional cloud song metadata, audio, lyrics, artwork, playback history or preference tables are required.
- The current share limit is 500 distinct video IDs per collection. Existing sharing behavior deduplicates IDs, skips device-local audio and songs without a video ID, and preserves collection order in the share. Keep these limits and behaviors.
- The recovery flow uses the existing share preview and download queue with its current destination selection, video-ID deduplication and error handling. It requires connectivity for resolving codes and unavailable tracks cannot necessarily be recovered from a video ID alone.
- A share represents the selected collection at the time it was shared or updated. Users can retain the code and update the share through existing controls. Deleted shares and missing codes cannot be resolved through this mechanism.
- This recovers a shareable list of songs. Favorites, Recently Played, playback session and sorting preferences stay in local SQLite. There is no new automatic cloud synchronization, account-wide library backup, ZIP/audio-file backup, local-device audio matching, backup page, import format or new backup endpoint.
- No new backup feature development is planned. If approved, Phase 4 only implements durable local download recovery and verifies the existing sharing path still works with it. Existing sharing service and D1 optimizations remain in place.

### 6.4 Affected code and implementation sequence

| Area | Expected implementation |
| --- | --- |
| `DownloadService.cs`, `DownloadItem.cs`, `ResumableDownload.cs` | Durable local queue lifecycle, restored transfer identity, safe checkpoint/recovery and idempotent completion |
| `LibraryDatabase.cs` and download persistence partial | Local task records, destination membership, receipt provenance, durable transitions and schema upgrade |
| `RemoteSharingService.cs`, `SharingService.cs` | Integrate persisted receipt provenance with existing share download flow; retain current D1 contract |
| `Downloads.razor`, `DownloadRow.razor`, `IDownloadNotificationService` and Android services | Restored-paused presentation, correct controls/counts and notifications |
| Regression tests and UI preview | Interrupted transfer, retry, share import and existing code recovery scenarios |

1. Add local download persistence migration, data contracts and recovery tests.
2. Move persistence into the production queue lifecycle. Restore tasks paused, protect referenced partials and reconcile existing audio and receipt state.
3. Verify that existing collection codes still preview and import through the same download queue, including repeated imports and shared collection destinations after restart.
4. Run baseline tests and build both platforms. Perform device recovery and collection-code checks.

### 6.5 Phase 4 acceptance criteria

- [ ] Force-stop or close while waiting, resolving, downloading or paused; reopen and recover unfinished tasks as paused in original order.
- [ ] Resume compatible partials using fresh stream access and correct range; incompatible or absent partials restart safely without merging wrong bytes.
- [ ] Cancelled tasks never reappear after restart; cleanup preserves unrelated files and valid referenced partials.
- [ ] Crash near final save cannot duplicate library entries or drop collection membership. Shared collection receipt remains idempotent.
- [ ] Denied requests, exhausted retries, disk-full scenarios and notification timeout retain actionable state and existing audio.
- [ ] Existing sharing creates and updates codes for ordered, deduplicated video IDs using the current D1 schema.
- [ ] Existing share codes remain usable from Android and Windows, including guest preview and import, without new backup infrastructure.
- [ ] Importing the same share again reuses existing saved video IDs and avoids duplicate audio or queue tasks.
- [ ] Share imports interrupted by restart resume through the durable local queue and retain valid destination collections.
- [ ] Existing share visibility, ownership, limits, deletion and download receipt behavior continue to pass regression checks.

## 7. Verification and release gates

### Automated baseline commands

Run from the repository root after each independently deliverable phase:

```powershell
dotnet run --project tests/DownloadLogic.Tests
node --test tests/lyrics-scroll.test.mjs tests/ui-motion.test.mjs sharing-worker/test/sharing.test.mjs website/scripts/prepare-release.test.mjs
dotnet build MusicPlayer/MusicPlayer.csproj -f net10.0-android
```

For Windows, build the exact target framework and architecture declared in `MusicPlayer/MusicPlayer.csproj` on the current machine. Use the existing project build/package settings. Run platform builds with available workloads; report any environment prerequisites preventing verification. Add focused regression tests for new behavior using existing `DownloadLogic.Tests` conventions, real SQLite and offline HTTP/native stubs. If the owner requests a release APK, follow the repository signing scripts and explicit version authorization separately from a verification build.

### Manual platform matrix

| Scenario | Android | Windows | Phase |
| --- | --- | --- | --- |
| Seek from UI and lyrics, delayed native readiness | Touch, notification, background | Mouse, keyboard, media controls | 1 |
| Shuffle order, Previous, repeat boundaries | Screen lock and notification | Window minimize and media controls | 1 |
| Native focus loss / output unplug | Bluetooth/headphone disconnect | Output switch, headset disconnect | 1 |
| Queue editing, drag and keyboard equivalents | Touch gesture and app navigation | Drag, keyboard and scaling | 2 |
| Session restart with deleted song | Force-stop and relaunch | Close process and relaunch | 2 |
| Favorites, recent and sorting | Offline, local + downloaded music | Offline, downloaded music and local when supported | 2 |
| UI transitions and gesture interruption | Touch, system back, app backgrounding | Mouse, keyboard, window resize | 3 |
| Reduced motion, themes and large-list scrolling | System settings and narrow layout | System settings, focus and scaled windows | 3 |
| Downloads across process termination | Force-stop/task removal; Android service timeout | Close app during transfer; reopen | 4 (provisional) |
| Existing collection share recovery | Paste code in Search and import | Paste code in Search and import | 4 (provisional) |
| Cross-platform collection code | Open a code shared on Windows | Open a code shared on Android | 4 (provisional) |

### Performance and usability checks

- Compare current and changed startup/catalog loads for 100, 500 and 1,000 songs using existing regression fixtures; investigate regressions rather than relying on a fixed machine-specific time target.
- Verify virtualized lists, artwork storage, lyrics scroll performance and progress coalescing remain effective while large queues, sorts, favorites and download recovery are active.
- Verify light/dark themes, narrow Android screens, Windows resizing and keyboard navigation. Check accessible names, focus, touch targets and queue reorder alternatives.
- Ensure online-only discovery and sharing failures do not prevent offline library playback, Favorites and Recently Played.

### Phase handoff

Each approved phase is accepted when its checklist, regression suite and available platform build/device checks are complete. Record commands, actual results, unresolved device verification and any scope changes. Present the result before moving to the next phase. Preserve existing release metadata unless the owner explicitly chooses a version change; preserve existing signing identity and user library upgrade compatibility.

## 8. Remaining review choices and exclusions

The playback and listening requirements are agreed. Section 5.8 records the implemented UI direction, motion timings and remaining device checks. Phase 4 remains provisional. The following proposals are written explicitly so they can be reviewed before or during the relevant phase; they are not additional settled requirements.

| Decision | Proposed default |
| --- | --- |
| Previous at first track / explicit Next at final track | Restart current on first Previous; do not wrap Next with Repeat Off |
| Manual duplicates and new source selection | Allow intentional duplicate occurrences; explicit source playback starts a new session |
| Shuffle after manual queue edits | Preserve intentionally positioned entries and reorder only automatic pending entries |
| Repeat All with manual Clear upcoming | Keep queue clear until explicitly rebuilt |
| Recent shelf/list size and clearing | Six on Home, 100 in list, optional clear action |
| Source view sorted playback | New explicit playback follows displayed source order |
| Permanent collection rename/reorder | Outside current agreed scope unless owner adds it |
| Phase 3 visual direction, motion timings and gestures | Review the APK and screenshots in section 5.8 |
| Phase 4 download recovery | Retained provisionally; decide whether to implement, defer or remove after Phase 3 |

The earlier recommendations of sleep timer, equalizer, gapless playback, language selection, quality settings, custom navigation redesign and personalized discovery remain possible future work. They do not need to delay Phases 1–3. Existing collection sharing (also used for manual collection recovery), playlist import, discovery, download quality and lyrics features continue to use their current behavior except where a phase directly integrates with them.

## 9. Reference files

- [Playback service](../MusicPlayer/Services/PlayerService.cs)
- [Now Playing](../MusicPlayer/Components/Shared/NowPlaying.razor)
- [Library database](../MusicPlayer/Services/LibraryDatabase.cs)
- [Library service](../MusicPlayer/Services/LibraryService.cs)
- [Download service](../MusicPlayer/Services/DownloadService.cs)
- [Resumable download](../MusicPlayer/Services/ResumableDownload.cs)
- [Local audio sync](../MusicPlayer/Services/LocalMusicSyncService.cs)
- [Lyrics cache](../MusicPlayer/Services/LyricsCache.cs)
- [Library storage design](LibraryStorage.md)
- [Local music design](LocalMusic.md)
- [Audio quality and storage](AudioQualityAndStorage.md)
- [Android update procedure](AndroidUpdates.md)
- [Regression suite guide](../tests/DownloadLogic.Tests/README.md)

Use the Android acceptance run in section 5.8 to review Phase 3. The owner can then decide whether to retain, defer or remove Phase 4.
