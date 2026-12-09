# Aurelia Local-First Library & Direct Google Drive Downloader Design

**Date:** 2026-12-09  
**Branch:** `codex/drive-resilience`  
**Selected Approach:** Cách 1 — Direct Google Drive Downloader into Single Local Library (Ponytail smallest complete change)

## 1. Intent & Why

Previously, Aurelia split music into two competing paths:
- Google Drive owned `Album`, `Nghệ sĩ`, `Bài hát`, `Nghe gần đây`, Hi-Res filtering, sorting, and `_driveQueue`, streaming through a 1 GiB hashed `drive-cache` (20–35s cold start on 24/96 FLAC).
- Local files (`Trên máy`) were isolated in a flat `ListView` (`LocalFolderPanel`) with no Album/Artist grouping, no Hi-Res filter, no Recent shelf, and fought with Drive over tabs and queues.

**Decision (Cách 1):** Google Drive becomes a **direct downloader** into the user's chosen Local Music Folder. All browsing, grouping, filtering, queueing, and playback run on **one unified Local Library** — instant playback, zero cache limits, original filenames, and 1:1 parity with the Full-App GlassUI preview.

## 2. Goals, Non-Goals & Anti-Goals

**Goals:**
- Single Local Library powering `Album`, `Nghệ sĩ`, `Bài hát`, `Nghe gần đây`, `Yêu thích`, and `GlobalSearch` (`Ctrl+K`).
- Direct Google Drive download flow (`Tải từ Google Drive`): pick destination folder if unset → open Google Picker → download selected FLACs directly to the local folder with progress bar + `Hủy`, skipping already-downloaded files (same name + non-zero size), without blocking local playback.
- Clean GlassUI Library matching the preview: remove `LocalFolderPanel`, `DriveTrackActions`, `DriveFolderFilterBox`, `ManageDriveLibraryButton` clutter, and startup tab-hijacking.
- One-click track playback with automatic queueing (`PlaybackQueue<LocalFolderTrack>`), inline Favorite (`♡/♥`), and cover art across Album/Artist cards, Recent shelf, and Song rows.

**Non-Goals (Ponytail — explicitly skipped):**
- No new SQLite database for local tracks — fast in-memory `LocalLibraryFilter` over `LocalFolderTrack[]` (single folder persisted in `music-folder.txt`; `shortcut: single local folder, upgrade to multi-folder only if requested`).
- Do not delete `Drive/` classes or `Aurelia.Tests` — keep `DriveClient`, `DriveFileDownload`, `DriveConnectionStore`, and all existing 171 tests compiling and passing.

**Anti-Goals:**
- Blocking local playback while Drive downloads run in the background.
- Overwriting or corrupting partial files on cancel (keep atomic `.part` download via `DriveFileDownload.SaveToFolderAsync`).

## 3. Milestones

1. **Milestone 1 — Local Library Filter & Grouping (`LocalLibraryFilter.cs` + Unit Tests)**
   - Enrich `LocalFolderTrack` with structured format metadata (`BitsPerSample`, `SampleRate`, `IsHiRes`, `AlbumArtist`, `DiscNumber`, `TrackNumber`).
   - Add `LocalLibraryFilter` supporting: Vietnamese diacritic-insensitive search (reusing `DriveLibraryFilter.SearchKey`), Hi-Res filter, sorting (`Gần đây`, `Tên A–Z`, `Chất lượng`), and Album / Artist card grouping (`LocalLibraryCard`).
   - Add `LocalLibraryFilterTests.cs` to verify grouping, filtering, and sorting.
2. **Milestone 2 — Direct Google Drive Downloader (`MainWindow.Drive.cs`)**
   - Change `DriveClicked` ("Tải từ Google Drive") to ensure `_localFolderPath` exists (prompting `FolderPicker` if needed), run `_drive.ImportAsync`, then download each selected track directly to `_localFolderPath` via `DrivePlayback.DownloadToFolderAsync` (skipping existing files of matching size, reporting `Đã tải X/Y bài`, supporting `Hủy`, and allowing playback controls while downloading).
   - Refresh the local library immediately after download completes.
3. **Milestone 3 — Unified GlassUI Library & Preview Parity (`MainWindow.xaml`, `MainWindow.LibraryView.cs`, `MainWindow.LocalFolder.cs`, `MainWindow.ShellNavigation.cs`)**
   - Remove `LocalFolderPanel`, `DriveTrackActions`, `LibraryOnDevice` tab, and startup tab-hijacking.
   - Tabs: `Album`, `Nghệ sĩ`, `Bài hát`, `Yêu thích`.
   - Compact filter bar: `Tất cả` / `Hi-Res`, `Sắp xếp` (`Gần đây`, `Tên A–Z`, `Chất lượng`), plus top-right `Chọn thư mục` & `Tải từ Drive` actions (with Drive account reconnect/disconnect neatly inside `Nguồn nhạc`).
   - Unified `Album` / `Nghệ sĩ` grid with embedded cover art, `Nghe gần đây` shelf with cover thumbnails, and `Bài hát` rows with 44×44 cover art, 1-click play + auto-queue, inline Favorite (`♡/♥`), and `⋯` (`Mở thư mục chứa file`).
   - Update `GlobalSearch` to search local Albums, Artists, and Songs cleanly.
4. **Milestone 4 — Build, Full Test Verification, Release Package & Commit**
   - Build `Aurelia.slnx` (`0 Warning, 0 Error`), run full `Aurelia.Tests` (all 171 existing + new `LocalLibraryFilterTests`), refresh standalone `Aurelia.App\bin\Aurelia-GlassUI\Aurelia.App.exe`, and commit.
