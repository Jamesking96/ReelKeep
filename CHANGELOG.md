# Changelog

All notable changes to ReelKeep. Versions follow `major.minor.patch`; each one is on the
[Releases](https://github.com/Jamesking96/ReelKeep/releases) page with a ready-to-run `ReelKeep.exe`.

## Unreleased

### Added
- **Playlists from any site.** ReelKeep no longer has rules for particular sites: it asks yt-dlp what a pasted link
  is – one video, a playlist / channel / user page, or a video that belongs to a playlist – so playlists work from
  every site yt-dlp supports. A page that only lists other lists (a channel's tabs) opens its first list.
- **Whole playlist** button whenever yt-dlp reports that a pasted video belongs to a playlist.
- Playlists whose listing has no titles show the picker straight away and fill titles and lengths in as they're found.
- Several pasted links that include playlist links: each playlist is expanded into its videos in the queue.
- **Thumbnail…** (right-click menu, and *Change thumbnail…* in Details): choose where an item's thumbnail comes from –
  the JPG beside the video, cover art built into the video / audio file, or the video's own thumbnail on its site –
  with previews. If none exist, *Pick a frame in the player* opens the video; pause on any frame and press
  *Use this frame*. The app's copy and the JPG beside the video are both updated.
- **The queue survives restarts.** Waiting, downloading and failed items are saved (`queue.json` beside the settings)
  and come back when ReelKeep opens; a download that was cut off starts again. A new option on the Queue page,
  *Carry on unfinished downloads automatically when ReelKeep opens*, decides whether they start by themselves (on by
  default) or wait, paused, for *Start / Resume*.
- **Queue selection:** click, Ctrl / Shift-click or **Ctrl+A** to select queue items; **Delete** removes them.
- **Queue right-click menu:** *Move to top*, *Move up*, *Move down*, *Move to bottom*, *Retry* (failed items) and
  *Remove from queue*, for one item or several at once. Waiting items start in queue order, so moving one up makes it
  start sooner; the order is kept across restarts.

### Fixed
- Closing ReelKeep mid-download now stops yt-dlp / ffmpeg instead of leaving them running in the background.
- After *Change folder…* the view reloads, so thumbnails and videos load from the new library folder straight away.

### Changed
- No site is named anywhere in the code or the UI; anything site-specific comes from yt-dlp at run time.
- Library ids that are plain numbers get yt-dlp's extractor name in front (`<extractor>-123456`) so ids from
  different sites can't collide.
- Titles that sites send HTML-escaped (`&#039;`) are decoded; thumbnails are tried from every candidate yt-dlp
  lists; the right-click menu says *Open on <host>*.
- SponsorBlock lookups send only a 4-character hash prefix of the video id (the API's private lookup), so they're
  made for every item without revealing which video it is.

## 1.1.0 — 2026-10-12

### Added
- **Folders:** a *Save to folder* option for new downloads (Options, *Multiple links* and the playlist picker), with
  naming tokens such as `{channel}` and a "use the playlist name" shortcut.
- **Move to folder…** for existing items (right-click menu, selection bar and Details panel). All of an item's files move
  together; clashes are renamed "Name (2)"; empty folders are removed.
- **Folders** section in the sidebar to browse and filter the library by folder.
- **Sign-in for restricted videos** (sidebar › *Sign-in*): a browser's sign-in (Firefox, Chrome, Edge, Brave, Opera,
  Vivaldi, Chromium) or a `cookies.txt` file, passed to yt-dlp.
- **Error details** for failed downloads with **Copy error**; *Copy error* also on the link box and error dialogs.

### Changed
- Failed downloads show a short, plain-English reason (e.g. "Age-restricted – set up Sign-in, then retry") instead of the
  raw last line of yt-dlp's output, and sign-in problems link to the fix.
- The Details panel, *Copy details* and the Queue show each item's folder.

## 1.0.0 — 2026-10-02

First release: download queue (up to 6 at once), video / audio (M4A, MP3, FLAC, WAV) / both, library with search, sort,
grid and list views, built-in player with chapters and mini player, clips, re-download, rename, delete to the Recycle
Bin, Details panel, playlist picker, light / dark / follow-Windows theme.
