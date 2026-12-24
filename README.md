<img src="src/PhotoRecull.App/Assets/AppIcon.256.png" alt="PhotoRecull logo" width="96" height="96">

# PhotoRecull

Repeat your Google Photos culls on your other copies: find and remove the copies in
OneDrive, on a NAS or in any other backup folder of photos you've already deleted from
Google Photos.

🌐 **Website:** [photorecull.com](https://photorecull.com/)
(setup and usage guides, [privacy policy](https://photorecull.com/privacy),
[terms of service](https://photorecull.com/terms))

## Why

iPhone photos back up to Google Photos, iCloud, **and** OneDrive, a NAS or another folder.
Deleting a photo from Google Photos also removes it from iCloud (they sync), but the other
backups keep their copy forever. Over years, they accumulate thousands of stale duplicates
you already curated out of Google Photos. Finding them by hand doesn't work: OneDrive renames
`IMG_4821.HEIC` to `20261025_092323544_iOS.heic` (its capture time in UTC), so only capture
times can tell which copy is which. PhotoRecull compares them for you.

## How it works

1. You select the photos you **still have** in Google Photos using the Google Photos
   Picker (opens in your browser, multi-select).
2. PhotoRecull scans your backup folders (OneDrive's Camera Roll, a NAS, any folder),
   identifies iPhone photos, and reads each one's capture time.
3. It matches those photos to Google photos by UTC timestamp (±2s, **one-to-one** —
   so a culled burst doesn't keep every frame).
4. iPhone photos with **no** match were deleted from Google Photos → they're
   flagged as removal candidates.
5. Review them in an HTML report, then **stage** (move for review) or **delete**.

> Note: because of a 2025 Google API change, the whole-library read API is gone — you
> pick the surviving photos manually. See [docs/SETUP.md](docs/SETUP.md).

## Quick start

Prerequisites: [.NET 10 SDK](https://dotnet.microsoft.com/download) and a Google OAuth
client — see **[docs/SETUP.md](docs/SETUP.md)** for the one-time Google Cloud setup and
`credentials.json`.

Caching and the review report are automatic, so the normal flow needs no extra flags:

```bash
# 1. Dry run (the default) — pick surviving photos in the browser. Auto-saves the
#    pick and opens an HTML report to review. Prints the stage/delete commands.
dotnet run --project src/PhotoRecull.Cli -- --onedrive "<Camera Roll folder>" --from 2026-08 --to 2026-08

# 2. Stage the candidates for review (reuses the cached pick — no re-picking)
dotnet run --project src/PhotoRecull.Cli -- --onedrive "<Camera Roll folder>" --from 2026-08 --to 2026-08 --stage

# 3. Once you're happy with the staged folder, delete it yourself,
#    or re-run with --delete (permanent).
```

No picking at all: give it a [Google Takeout](https://takeout.google.com) export of Google
Photos instead, and clean up any range at once:

```bash
dotnet run --project src/PhotoRecull.Cli -- --onedrive "<Camera Roll folder>" --from 2020-01 --to 2025-12 --takeout takeout-001.zip --takeout takeout-002.zip
```

See [docs/USAGE.md](docs/USAGE.md#google-takeout-instead-of-picking).

Tidy up in iCloud Photos, or another library, instead? Give the command-line version its
folder, and it compares your backup with that:

```bash
dotnet run --project src/PhotoRecull.Cli -- --onedrive "<Camera Roll folder>" --from 2026-08 --to 2026-08 --source-folder "<iCloud Photos folder>"
```

See [docs/USAGE.md](docs/USAGE.md#library-folder-instead-of-google-photos).

Any other backup folder works the same way with `--path`, such as Synology Photos' mobile
backup on a NAS (File Explorer must already be able to open it). Only that month's
folders are read:

```bash
dotnet run --project src/PhotoRecull.Cli -- --path "\\nas\home\Photos\MobileBackup\iPhone" --from 2026-08 --to 2026-08
```

Add `--stage "\\nas\home\PhotoRecull staged"` to keep the staged photos on the NAS,
outside the `Photos` folder that Synology Photos shows. See
[docs/USAGE.md](docs/USAGE.md#network-folders).

Work **one month at a time** so the manual pick stays manageable, and prefer
`--dry-run`/`--stage` over `--delete`.

## Documentation

- **[docs/SETUP.md](docs/SETUP.md)** — Google Cloud / OAuth setup
- **[docs/USAGE.md](docs/USAGE.md)** — full command-line reference and workflows
- **[docs/STORE.md](docs/STORE.md)** — packaging and publishing the Windows app to the Microsoft Store
- **[docs/LOCALIZATION.md](docs/LOCALIZATION.md)** — translating the app, and trying a language or a pseudo-language
- **[Website](https://photorecull.com/)**, with the
  [privacy policy](https://photorecull.com/privacy) and
  [terms of service](https://photorecull.com/terms)

## Repository layout

| Folder | Contents |
|---|---|
| `src/PhotoRecull.Core` | Scanning, matching, the Google Photos Picker client, stage/delete, the cleanup library. Shared by every front end. |
| `src/PhotoRecull.Cli` | The command-line app, including the HTML review report |
| `src/PhotoRecull.App` | The Windows app (WinUI 3): setup, the Library, and a full cleanup of any backup folder, such as OneDrive's Camera Roll or a NAS (pick, date range, scan, review, stage or delete); target folders in Settings |
| `tests/PhotoRecull.Tests` | xUnit tests |

To run the Windows app: `dotnet run --project src/PhotoRecull.App`. It keeps its settings,
cleanups, picks and Google sign-in in a SQLite database, `%LOCALAPPDATA%\PhotoRecull\photorecull.db`. With the library
backup on, a copy without the sign-in goes to `Apps\PhotoRecull` in OneDrive, or another folder.
See [docs/SETUP.md](docs/SETUP.md#windows-app-built-in-google-client) for giving it a built-in Google client.

The Microsoft Store build is paid, with a free trial that stages and deletes in one cleanup;
builds from source and the command-line app are never limited. See
[docs/STORE.md](docs/STORE.md#paid-with-a-free-trial).

## Tests

```bash
dotnet test
```

The two sample images under `tests/PhotoRecull.Tests/TestData/` are neutral stock photos
stamped with only the EXIF the tests need (no location or personal data).

## License

MIT — see [LICENSE](LICENSE).
