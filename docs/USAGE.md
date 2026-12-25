# Usage

```bash
dotnet run --project src/PhotoRecull.Cli -- --path <folder> [options] <mode>
```

You must supply `--path`. The **mode** defaults to a dry run; pass `--stage` or
`--delete` to act on the candidates.

## Parameters

### Target

| Flag | Description |
|------|-------------|
| `--path <folder>` | **Required.** The folder your iPhone photos are backed up to. |
| `--target <name>` | What messages call the folder. Default: told from the folder (OneDrive, Synology Photos, the NAS's name, or the folder's own name). |
| `--onedrive <folder>` | Same as `--target onedrive --path <folder>`. |
| `--cameras <which>` | Which photos to match: `iphone` (the default), `phones` (iPhone and Android) or `all` (any phone or camera). The others are skipped and left alone. `--all-cameras` is the same as `--cameras all`. See [How matching works](#how-matching-works). |

Any folder works, whichever app backs up to it, as long as it holds the original photo
files. It's read with its subfolders; ones named after dates (`2026\01`, or `2026-01`)
are only read when the range can be in them, with two days' margin for time zones.
PhotoRecull's own stage folders and NAS housekeeping folders (`@eaDir`, `#recycle`,
`#snapshot`) are skipped. For example:

- **OneDrive:** your local (synced) Camera Roll folder, e.g.
  `C:\Users\you\OneDrive\Pictures\Camera Roll`, with the year and month folders OneDrive
  can sort uploads into.
- **A NAS:** a network folder or mapped drive that File Explorer can already open, such
  as Synology Photos' mobile backup, `\\nas\home\Photos\MobileBackup\iPhone`. See
  [Network folders](#network-folders).

### Mode (default: dry run)

| Flag | Description |
|------|-------------|
| *(none)* | **Default.** Dry run — show candidates and write the report; change nothing. |
| `--dry-run` | Explicit dry run (same as the default). |
| `--stage [dir]` | Move candidates to a folder for manual review. `dir` is optional and defaults to `_staged_<range>` (e.g. `_staged_2026-08`). Nothing is deleted — review the folder, then delete it yourself. |
| `--delete` | **Permanently** delete candidates. Prompts for confirmation unless `--yes`. |

After a dry run with candidates, the tool prints the ready-to-run `--stage` and
`--delete` commands, pre-filled with your paths, range, and cache.

### Date range

| Flag | Description |
|------|-------------|
| `--from <date>` | Start of range: `YYYY-MM` or `YYYY-MM-DD`. `YYYY-MM` expands to the 1st. |
| `--to <date>` | End of range: `YYYY-MM` or `YYYY-MM-DD`. `YYYY-MM` expands to the last day. |

The date range filters the **target** side. The Google Photos Picker has no date
filter, so in the browser you select the surviving photos for that range yourself.
Omit both flags to scan the entire library (not recommended — the manual pick becomes
huge). Process one month at a time.

### Google Takeout (instead of picking)

| Flag | Description |
|------|-------------|
| `--takeout <path>` | A [Google Takeout](https://takeout.google.com) export of Google Photos: one of its `.zip` files, read without extracting, the folder with all of them, or the folder it was extracted to. Repeat it for every `.zip`, or give the folder once. |

Picking the photos you kept is the slow part, and Takeout skips it: an export holds every
photo and video in your Google Photos library, each with a JSON file of its capture time.
PhotoRecull reads those capture times and matches them exactly as it matches a pick. There's
no Google sign-in and nothing to select, so you can clean up years at once:

```bash
dotnet run --project src/PhotoRecull.Cli -- --path "<Camera Roll folder>" --from 2020-01 --to 2025-12 --takeout takeout-001.zip --takeout takeout-002.zip
```

- **Create the export** at [takeout.google.com](https://takeout.google.com): deselect all,
  select **Google Photos**, and choose **.zip** (a `.tgz` export must be extracted first).
  Google emails you when it's ready, which can take hours for a large library.
- **What counts as kept:** every item in the export, once: an album's own copy of a photo
  (same Google Photos link) counts once, and items the export marks as in the trash are
  left out. Only Google Photos' folder is used: an export can hold other products too.
- **What was read:** it ends with how many files it analyzed, of which types, and which
  types it skipped.
- **What couldn't be read:** a `.zip` that isn't available (a network drive that dropped
  out, say) or a photo's `.json` that can't be read is listed, and you choose to retry, skip
  or cancel. Photos in what you skip look deleted from Google Photos, so their copies may be
  listed for removal. With no one to answer, the run stops.
- **New:** compare a dry run with `--takeout` against one with a pick, for a month you
  know, before you stage or delete from a Takeout run.
- **It's a snapshot:** a photo deleted from Google Photos after the export still counts as
  kept, so it stays. Cull first, then export. A photo taken after the export isn't in it,
  kept or not, so only days before the export are looked at, whatever `--to` says. An
  export's `.zip` names have its date, so keep them; without them it's the day before the
  last photo of the `.zip` or folder whose photos end first.
- `--takeout` replaces the picker, so `--repick`, `--cache` and `--credentials` don't apply.

### Library folder (instead of Google Photos)

| Flag | Description |
|------|-------------|
| `--source-folder <path>` | The folder of the library you keep, read with its subfolders: the folder iCloud for Windows keeps in sync with iCloud Photos, or any library you curate. It can't be the backup folder, or inside it. |

If you tidy up somewhere other than Google Photos, show PhotoRecull that library instead:
every photo in the folder counts as kept, from any camera, and the copies in your backup
with no match are the ones you deleted. For iCloud Photos, use the folder iCloud for
Windows syncs (Photos in File Explorer's navigation pane, or `Pictures\iCloud Photos`).

```bash
dotnet run --project src/PhotoRecull.Cli -- --onedrive "<Camera Roll folder>" --from 2026-08 --to 2026-08 --source-folder "C:\Users\you\Pictures\iCloud Photos\Photos"
```

- **Read whole:** every subfolder, whatever `--from`/`--to` say, so a kept photo in an album
  named after another month still counts. Only recycle bins, snapshots, Synology's
  thumbnails (`@eaDir`) and PhotoRecull's stage folders are skipped. Capture times are read
  the same way as the backup's.
- **Live Photos:** a kept Live Photo keeps both its photo and its video in the backup, even
  where the backup stores the video under another name.
- **Separate folders:** the library and the backup can't be the same folder or one inside
  the other, also through a junction or symbolic link. Nor can the `--stage` folder be
  inside the library, where the photos to remove would count as kept.
- **With a time zone** (iPhone photos, most phones): matched one-to-one, like a pick.
- **Without a time zone** (some cameras, older iPhones): a copy stays whenever such a photo
  could be it, in any time zone, so these only ever keep.
- **Without any capture time** (some screenshots and edited images): their copies can't be
  recognised, so PhotoRecull lists them as a warning. Check the review before you stage
  or delete.
- **The library must be complete:** a photo that's only in the cloud, not downloaded to the
  PC, may not be read, and its backup copies would be marked to remove. Make sure iCloud
  for Windows has downloaded your photos, and check the review before you stage or delete.
- `--source-folder` replaces Google Photos, so it can't be combined with `--takeout`, and
  `--repick`, `--cache` and `--credentials` don't apply.

### Picker cache

Caching is **on by default**: your pick is saved to `<range>.json` (e.g.
`2026-08.json`) and reused automatically on later runs, so the picker and Google
sign-in are skipped. This is what lets `--dry-run` → `--stage` → `--delete` run from a
single pick with no re-picking.

| Flag | Description |
|------|-------------|
| `--cache <file.json>` | Override the default cache file path. |
| `--repick` | Ignore the cache and open the picker again, overwriting it. Use when your Google Photos have changed. |
| `--no-cache` | Don't save or reuse any cache — open the picker every run. |

The cache stores only timestamps (no image data). If a cache's date range differs from
`--from`/`--to`, the tool warns you to `--repick`.

### Authentication

| Flag | Description |
|------|-------------|
| `--credentials <file>` | Path to the Google OAuth `credentials.json`. Default: `credentials.json` in the working directory. Not needed when reusing a `--cache`. |
| `--browser <name\|path>` | Browser used for Google sign-in and the Google Photos picker: `chrome`, `edge`, `firefox`, an executable name, or a full path. Default: system default. Handy to sign in to Google via a browser that isn't your default. The HTML report always opens in your default browser. |

### Output

| Flag | Description |
|------|-------------|
| `--report [file.html]` | Generate a visual HTML review with thumbnails (HEIC decoded to JPEG). **Generated automatically on `--dry-run`.** `file` is optional and defaults to `<range>.html` (e.g. `2026-08.html`). Opens in your default browser. One timeline, newest first and grouped by day (UTC): photos to remove are dimmed and outlined in red next to the ones that stay, and bursts are stacked (click a stack to see its frames). A filter at the top shows all photos, hides the ones to remove, or shows only those. Click a photo to open the original file. |
| `--no-report` | Suppress the automatic dry-run report. |
| `--output <file.csv>` | Write the candidate list to CSV. |

### Confirmation

| Flag | Description |
|------|-------------|
| `--yes`, `--force` | Skip the confirmation prompt for `--stage` / `--delete`. With `--delete` this removes files with no prompt — use carefully. |

### Help

| Flag | Description |
|------|-------------|
| `--help`, `-h` | Show built-in help. |

## Recommended workflow (safe → destructive)

Caching and the review report are on by default, so a normal flow needs no extra flags:

```bash
# 1. Pick once. Auto-saves the pick to 2026-08.json and opens 2026-08.html to review.
dotnet run --project src/PhotoRecull.Cli -- --onedrive "C:\...\Camera Roll" --from 2026-08 --to 2026-08 \
  --dry-run --browser chrome

# 2. Stage candidates. Reuses 2026-08.json automatically — no re-picking.
dotnet run --project src/PhotoRecull.Cli -- --onedrive "C:\...\Camera Roll" --from 2026-08 --to 2026-08 --stage

# 3. Inspect _staged_2026-08, drag anything wrong back into Camera Roll,
#    then delete the staged folder yourself — or, if fully confident:
dotnet run --project src/PhotoRecull.Cli -- --onedrive "C:\...\Camera Roll" --from 2026-08 --to 2026-08 --delete --yes
```

After a dry run with candidates, the tool prints the exact stage command, pre-filled with
your paths, range, and cache.

For another folder, swap `--onedrive "C:\...\Camera Roll"` for `--path "<folder>"`,
e.g. `--path "\\nas\home\Photos\MobileBackup\iPhone"`.

## Network folders

PhotoRecull reads a NAS as a network folder; it doesn't use Synology's or any other
NAS's API.

- **Folders:** a backup filed in date folders, like Synology Photos', is read a month at
  a time: only the months a cleanup's dates can be in, so a month takes seconds rather
  than a scan of the whole library.
- **Stage folder:** the app stages photos outside the `Photos` folder that Synology Photos
  shows, e.g. `\\nas\home\PhotoRecull staged\2026-08-01_2026-08-31`, so they don't show up
  in Synology Photos again; other folders get one next to them. With the CLI, `--stage`
  defaults to `_staged_<range>` in the current folder; pass a folder on the NAS to keep
  the move on the NAS.
- **Delete:** deleting over the network skips the Windows Recycle Bin. Turn on the NAS's
  own recycle bin for the shared folder to be able to undo it: on Synology, Control
  Panel › Shared Folder › Edit (deleted photos then wait in the share's `#recycle`
  folder); on QNAP, the shared folder's Network Recycle Bin (`@Recycle`).

## How matching works

- OneDrive iPhone photos are detected by filename (`YYYYMMDD_hhmmssSSS_iOS.ext`); other
  photos (such as Synology's `IMG_1234.HEIC`) by EXIF (`Make=Apple`, `Model` contains
  `iPhone`), and videos by their QuickTime metadata. Android phones are told by their
  maker in EXIF (Google, Samsung, Xiaomi, OnePlus and others), or, without one, by the
  names their camera apps give (`PXL_…`, `IMG_20260411_103333.jpg`). By default other
  cameras' files are skipped; `--cameras phones` adds Android phones, and `--cameras all`
  every camera. The app scans every photo and has the choice in Review, where iPhone and
  Android is the default. Review can also show and remove only photos or only videos; a
  Live Photo counts as a photo.
- Capture time is normalized to UTC: OneDrive filenames encode UTC directly; EXIF times
  use `DateTimeOriginal` + `OffsetTimeOriginal` + `SubSecTimeOriginal`; videos use the
  time recording started (Apple's `creationdate`). Videos without it, and files without
  a capture time (screenshots, saved images), are skipped.
- A photo saved without its time zone (some cameras, older iPhones) is placed in the PC's
  time zone as a best guess, but it isn't matched one-to-one: it stays whenever any
  picked photo could be it, in that time zone or any other. Without a time zone, which
  photo of a moment was kept can't be told, so a burst from such a camera stays whole
  when one frame was kept. Near the range's first or last day, where it could belong to
  the range next door, it's skipped. A wrong guess can only keep a photo, never remove
  one.
- A Live Photo's video (`IMG_1234.MOV` next to `IMG_1234.HEIC`) counts as part of its
  photo, as in Google Photos: it's kept, staged or deleted together with the photo.
- Matching is **one-to-one** within a ±2s tolerance: each Google photo keeps at most one
  target file (the nearest). Burst frames you culled in Google Photos therefore show
  up as removal candidates instead of all being kept.
