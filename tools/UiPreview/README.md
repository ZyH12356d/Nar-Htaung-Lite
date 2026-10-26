# UI preview

The player includes the production LRCLIB matching and lyrics UI with a local HTTP fixture.
Open lyrics, tap a line, adjust Timing, scroll manually and resume Follow song, then skip
tracks while the full lyrics view stays open. Choose lyrics previews and saves a match.
Search `plain`, `missing`, or `busy` to exercise unsynced, no-result, and provider-error states.
Check at 320/390 px, landscape, and desktop widths. Fixture words are original sample text;
the preview never contacts LRCLIB or YouTube, and its temporary lyrics cache is per session.

Check Select tracks on Home and All downloads, Select all/Deselect all, a filtered selection,
cancelled confirmation, and deleting the selection. Select collections excludes All downloads.
Test both keep/delete downloaded-song choices, deleting an empty collection, and removing
several members from a custom collection while retaining All downloads. The add/create picker
has its own Select all. Reloading resets these fixture-only changes.

This development-only host compiles the app's actual Razor screens and stylesheet.
It uses local artwork and fixture services; it never downloads music or contacts YouTube.
Nothing in this project is packaged in the Android app.

`/preview/local-music` exercises the explicit Sync device music action, success and denied
access notices, and the Music/Podcasts folder groups. The fixture has no native permission
prompt or real storage access. Repeat Sync to check deduplication, open the Music group,
add an existing app song, and verify the explanatory folder text and local-file deletion
notice. All music combines fixture downloads with synced songs.

The Downloads fixtures include active, queued, paused, completed, failed, and cancelled cards.
Check per-track and whole-queue pause/resume/cancel, the Paused filter, and Clear finished.
These controls simulate queue state; production transfer and notification behavior is covered
by the offline tests and the Android device checklist.

The `/preview/downloads/1000` route runs progress updates at 20 Hz with 1000 queued requests.
Check that only a viewport-sized window of download rows exists in the DOM, scrolling reaches
Track 1000 without jumps, and Complete current download moves Track 0001 to Saved while
Track 0002 takes the top position. Queue order is oldest first with the current transfer ahead
of waiting/paused entries. Check filters, pause/resume/cancel, both themes and 320/390 px widths.

From the repository root:

~~~powershell
dotnet run --project tools/UiPreview --urls http://localhost:5180
~~~

Open the home, search, collection, downloads, and player screens. Playback controls simulate
state changes without audio. The /preview/empty route clears only the preview's fixture library.
Use a fresh browser session to restore fixtures. Check widths of 320, 390, 768 and 1280 pixels,
both themes, long Burmese and English titles, player expansion/collapse, seeking, queue selection,
download filters, and delete confirmation.
The collection fixtures include a Late night collection. Check creating a collection with
existing songs, filtering and adding more songs, removing membership, an empty collection,
the optional download destination dialog, and Previous in the mini player.
Collection changes in this preview are held in memory; the offline regression checks exercise
the production collection persistence code.

Home includes a horizontal collection shelf with several fixture collections. Open Sunday
mornings while another collection is playing, use its Shuffle button, inspect the two-song
queue, and return Home to check that the active queue stays intact. Home shuffle should select
all seven fixture tracks. The empty collection should stop playback and disable shuffle.

The /preview/startup route holds the actual branded startup component on screen for visual
review; /preview/startup-error shows its error message. In the app, the component appears
while the library/player initializes and disappears as soon as initialization completes.

The /preview/search-results route renders fixture search results, and /preview/review
shows three phone screens together for visual review.

The `/preview/playlist` route shows the playlist import view inside the actual Search page.
Check selecting individual tracks, Select all/Deselect all, disabling collection saving,
editing the collection name, and queuing the selection at phone widths. Its network and queue
are simulated; the offline regression suite checks the production playlist importer and queue.

Large-library previews are available at `/preview/library/100`, `/preview/library/500`,
and `/preview/library/1000`. These use synthetic songs with two collections. Check that the
track DOM contains only a small window of rows, the last track remains reachable, filtering
updates the virtual list, and the picker and player queue remain usable.

`/preview/lyrics-performance` shows 400 original timed lyric lines with a running fixture
clock. Check manual scrolling, Follow song, seeking, and choosing plain lyrics. Search
for `boundary-test` to force an unexpected lyrics failure; player controls must remain
usable, and Retry lyrics should restore the card. This fixture cannot measure Android
native playback performance.
