using System.Globalization;
using PhotoRecull.Cli;
using PhotoRecull.Core;
using PhotoRecull.Core.Settings;
using PhotoRecull.Core.Storage;

// The command line is in English: Core's translated strings would otherwise mix
// with its own. Numbers still follow the user's regional format.
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");

// ---------------------------------------------------------------------------
// CLI argument parsing
// ---------------------------------------------------------------------------

string? targetName      = null;   // --target <name>
string? targetFolder    = null;
string? credentialsPath = "credentials.json";
string? stageFolder     = null;
string? outputCsv       = null;
string? outputHtml      = null;
DateOnly? fromDate      = null;
DateOnly? toDate        = null;
string? browser         = null;
string? cachePath       = null;
bool repick             = false;
bool noCache            = false;
bool noReport           = false;
bool dryRun             = false;
bool deleteMode         = false;
bool assumeYes          = false;
bool wantStage          = false;   // --stage given (folder may be defaulted)
bool wantHtml           = false;   // --report given (file may be defaulted)
PhotoFilter cameras     = PhotoFilter.IphoneOnly;   // --cameras iphone|phones|all (--all-cameras: all)
List<string> takeoutPaths = [];    // --takeout <zip or folder>, any number: instead of the picker
string? sourceFolder    = null;    // --source-folder <folder>: a library folder as what you kept, instead of Google Photos

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--target":      targetName      = args[++i]; break;
        case "--path":        targetFolder    = args[++i]; break;
        case "--onedrive":    targetName      = "onedrive"; targetFolder = args[++i]; break;
        case "--credentials": credentialsPath = args[++i]; break;
        case "--stage":
            wantStage = true;
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) stageFolder = args[++i];
            break;
        case "--output":      outputCsv       = args[++i]; break;
        case "--report":
            wantHtml = true;
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) outputHtml = args[++i];
            break;
        case "--browser":     browser         = args[++i]; break;
        case "--cache":       cachePath       = args[++i]; break;
        case "--repick":      repick          = true;      break;
        case "--no-cache":    noCache         = true;      break;
        case "--no-report":   noReport        = true;      break;
        case "--dry-run":     dryRun          = true;      break;
        case "--delete":      deleteMode      = true;      break;
        case "--all-cameras": cameras         = PhotoFilter.All; break;
        case "--cameras":
            if (i + 1 >= args.Length || ParseCameras(args[i + 1]) is not { } chosen)
            {
                Console.Error.WriteLine("ERROR: --cameras needs iphone, phones or all after it.");
                return 1;
            }
            cameras = chosen;
            i++;
            break;
        case "--takeout":
            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("ERROR: --takeout needs a Google Takeout .zip file or folder after it.");
                return 1;
            }
            takeoutPaths.Add(args[++i]);
            break;
        case "--source-folder":
            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("ERROR: --source-folder needs the folder of the library you keep after it.");
                return 1;
            }
            sourceFolder = args[++i];
            break;
        case "--yes":
        case "--force":       assumeYes       = true;      break;
        case "--from":        fromDate        = ParseDateArg(args[++i], "--from", startOfMonth: true);  break;
        case "--to":          toDate          = ParseDateArg(args[++i], "--to",   startOfMonth: false); break;
        case "--help":
        case "-h":
            PrintHelp();
            return 0;
        default:
            Console.Error.WriteLine($"Unknown argument: {args[i]}");
            PrintHelp();
            return 1;
    }
}

if (targetFolder is null)
{
    Console.Error.WriteLine("ERROR: --path <folder> is required.");
    PrintHelp();
    return 1;
}

// Any folder works; the name is only what messages call it. "onedrive" and
// "synology" are what --target took when it chose between two kinds of target.
var targetDisplayName = targetName?.ToLowerInvariant() switch
{
    null => SyncTargets.SuggestedName(targetFolder, []),
    "onedrive" => "OneDrive",
    "synology" => "Synology Photos",
    _ => targetName,
};

// Dry run is the default. An action mode (--stage / --delete) overrides it.
dryRun = !wantStage && !deleteMode;

if (fromDate.HasValue && toDate.HasValue && fromDate > toDate)
{
    Console.Error.WriteLine("ERROR: --from date must be earlier than --to date.");
    return 1;
}

// Caching is on by default: the pick is saved to (and reused from) a file named
// after the date range, unless --no-cache. --cache overrides the path; --repick
// forces a fresh pick.
string? effectiveCache = noCache ? null : (cachePath ?? $"{DefaultLabel(fromDate, toDate)}.json");

// A Google Takeout export replaces the picker: no Google sign-in, nothing to cache.
bool useTakeout = takeoutPaths.Count > 0;

// A library folder replaces Google Photos altogether: what's in it is what you kept.
bool useSourceFolder = sourceFolder is not null;
if (useSourceFolder && useTakeout)
{
    Console.Error.WriteLine("ERROR: Use --source-folder or --takeout, not both: each is the whole of what you kept.");
    return 1;
}
if (useSourceFolder && FolderSource.FoldersOverlap(sourceFolder!, targetFolder))
{
    Console.Error.WriteLine("ERROR: The library folder and the backup folder can't be the same, or one inside the other: every photo would match itself.");
    return 1;
}
// Staging into the library would put the photos to remove back among the ones you kept,
// where its sync could upload them again.
if (useSourceFolder && wantStage
    && FolderSource.FoldersOverlap(sourceFolder!, Path.GetFullPath(stageFolder ?? $"_staged_{DefaultLabel(fromDate, toDate)}")))
{
    Console.Error.WriteLine("ERROR: The stage folder can't be inside the library folder, or contain it: the photos to remove would count as kept.");
    Console.Error.WriteLine("Pass --stage with a folder outside the library folder.");
    return 1;
}

// When reusing a cache we never touch Google, so credentials aren't required.
bool useCache = !useTakeout && !useSourceFolder && effectiveCache is not null && File.Exists(effectiveCache) && !repick;

if (!useTakeout && !useSourceFolder && !useCache && !File.Exists(credentialsPath))
{
    Console.Error.WriteLine($"""
        ERROR: Google OAuth credentials file not found: {credentialsPath}

        To set up:
          1. Go to https://console.cloud.google.com
          2. Create a project and enable the "Photos Picker API"
          3. Create OAuth 2.0 credentials (Desktop app) and download as credentials.json
          4. Place credentials.json in the folder you run from, or pass --credentials <path>
        See docs/SETUP.md for details.
        """);
    return 1;
}

// ---------------------------------------------------------------------------
// Step 1: Authenticate and fetch Google Photos timestamps
// ---------------------------------------------------------------------------

var rangeLabel = DescribeRange(fromDate, toDate);
Console.WriteLine($"Date range  : {rangeLabel}");

List<DateTimeOffset> googleTimestamps;
// Kept photos whose time zone isn't known, from a library folder: they only ever keep.
List<DateTime> keptClockTimesWithoutZone = [];
// A library's Live Photo videos, by their own recording start: they only keep backup videos.
List<DateTimeOffset>? keptVideoTimestamps = null;
List<DateTime>? keptVideoClockTimesWithoutZone = null;
// The library's online-only OneDrive name times as UTC moments: they only ever keep.
List<DateTimeOffset> keptAtAnyOffsetToo = [];

if (useSourceFolder)
{
    Console.Write($"Reading the library folder {sourceFolder}... ");
    try
    {
        var kept = FolderSource.ReadKeptPhotos(sourceFolder!);
        googleTimestamps = kept.Timestamps;
        keptClockTimesWithoutZone = kept.ClockTimesWithoutZone;
        keptVideoTimestamps = kept.VideoTimestamps;
        keptVideoClockTimesWithoutZone = kept.VideoClockTimesWithoutZone;
        keptAtAnyOffsetToo = kept.NameTimesThatMayBeUtc;
        int total = kept.Timestamps.Count + kept.ClockTimesWithoutZone.Count + kept.WithoutCaptureTime.Count;
        Console.WriteLine($"{total} photos and videos.");
        if (kept.ClockTimesWithoutZone.Count > 0)
            Console.WriteLine($"  {kept.ClockTimesWithoutZone.Count} have no time zone: a copy stays whenever one of them could be it, in any time zone.");
        if (kept.WithoutCaptureTime.Count > 0)
        {
            Console.WriteLine($"  WARNING: {kept.WithoutCaptureTime.Count} have no capture time, so their copies can't be recognised and may be marked to remove. Check the review before you stage or delete:");
            foreach (var path in kept.WithoutCaptureTime.Take(5))
                Console.WriteLine($"    {path}");
            if (kept.WithoutCaptureTime.Count > 5)
                Console.WriteLine($"    ... and {kept.WithoutCaptureTime.Count - 5} more");
        }
        if (total == 0)
        {
            Console.Error.WriteLine("ERROR: The library folder has no photos or videos. Check the folder, and that its photos are downloaded, not only in the cloud.");
            return 1;
        }
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"\nERROR: Couldn't read the library folder: {ex.Message}");
        return 1;
    }
}
else if (useTakeout)
{
    // Every photo in the export, so no date range to pick in: --from/--to only choose
    // which of the target's photos are looked at.
    const string readingTakeout = "Reading the Google Takeout export... ";
    Console.Write(readingTakeout);
    int zipsShown = 0;
    var takeoutProgress = new ConsoleProgress<TakeoutProgress>(p =>
    {
        if (Console.IsOutputRedirected || p.ZipsRead == zipsShown || p.Zips < 2)
            return;
        zipsShown = p.ZipsRead;
        Console.Write($"\r{readingTakeout}{(p.ZipsRead == p.Zips ? "" : $"{p.ZipsRead} of {p.Zips} .zip files ")}".PadRight(readingTakeout.Length + 24)
            + $"\r{readingTakeout}");
    });
    try
    {
        var export = new GoogleTakeout(takeoutPaths);
        var takeout = export.Read(takeoutProgress);
        while (takeout.Problems.Count > 0)
        {
            PrintTakeoutProblems(takeout.Problems);
            Console.Write("Retry, skip them, or cancel? (retry/skip/cancel): ");
            var answer = Console.ReadLine()?.Trim().ToLowerInvariant();
            if (answer is "skip" or "s")
                break;
            if (answer is not ("retry" or "r"))
            {
                Console.Error.WriteLine("\nCancelled: the export wasn't read whole. Nothing was changed.");
                return 1;
            }
            Console.Write("Reading those again... ");
            takeout = export.Read(takeoutProgress);
        }
        googleTimestamps = takeout.Timestamps;
        Console.WriteLine($"{googleTimestamps.Count} photos and videos in Google Photos"
            + (takeout.Trashed > 0 ? $" ({takeout.Trashed} in the trash left out)." : "."));
        PrintTakeoutFiles(takeout);
        if (googleTimestamps.Count == 0)
        {
            Console.Error.WriteLine("ERROR: The export has no Google Photos items. Choose Google Photos when you create it, and give every .zip file of it.");
            return 1;
        }
        // In UTC, as the days of --from and --to are.
        var lastDayInExport = takeout.LastWholeDay(TimeZoneInfo.Utc)!.Value;
        if (toDate is null || toDate > lastDayInExport)
        {
            if (fromDate > lastDayInExport)
            {
                Console.Error.WriteLine($"ERROR: The export only tells about photos up to {lastDayInExport:yyyy-MM-dd}. Create a new one for later photos.");
                return 1;
            }
            toDate = lastDayInExport;
            rangeLabel = DescribeRange(fromDate, toDate);
            Console.WriteLine($"  Only photos up to {lastDayInExport:yyyy-MM-dd} are looked at: later ones may have been taken after the export.");
        }
        Console.WriteLine("  Photos deleted from Google Photos after the export still count as kept: export again to clean those up.");
    }
    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"\nERROR: Couldn't read the Google Takeout export: {ex.Message}");
        return 1;
    }
}
else if (useCache)
{
    // Reuse a previous pick — no picker, no Google auth.
    try
    {
        var cache = PickCache.Load(effectiveCache!);
        googleTimestamps = cache.Timestamps;
        Console.WriteLine($"Loaded {googleTimestamps.Count} Google timestamps from cache: {effectiveCache}");
        Console.WriteLine($"  captured {cache.CapturedAtUtc:yyyy-MM-dd HH:mm} UTC for range {DescribeRange(cache.From, cache.To)}");
        Console.WriteLine("  (use --repick to select photos again)");
        if (cache.From != fromDate || cache.To != toDate)
            Console.WriteLine($"  WARNING: cache range differs from current --from/--to ({rangeLabel}). Re-run with --repick to refresh.");
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"ERROR: Failed to read cache {effectiveCache}: {ex.Message}");
        return 1;
    }
}
else
{
    Console.WriteLine("Authenticating with Google Photos (Picker API)...");

    // Picker uses a different scope than the retired Library API, so it needs its
    // own token store — reusing the old one would load a token without the picker scope.
    var tokenStore = Path.Combine(AppContext.BaseDirectory, "token_store_picker");

    HttpClient http;
    GooglePhotosPickerClient pickerClient;
    try
    {
        var oauthClient = await GooglePhotosPickerClient.LoadOAuthClientFromCredentialsFileAsync(credentialsPath);
        pickerClient = new GooglePhotosPickerClient(oauthClient, new FolderGoogleTokenStore(tokenStore), browser);
        http = await pickerClient.AuthorizeAsync(onReauthenticatingAfterExpiredToken: () =>
            Console.WriteLine("Cached Google token has expired or was revoked — re-authenticating..."));
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"ERROR: Google Photos authentication failed: {ex.Message}");
        return 1;
    }

    try
    {
        int lastReported = 0;
        bool picked = false;
        var progress = new ConsoleProgress<PickerProgress>(p =>
        {
            switch (p)
            {
                case PickerProgress.OpenedInBrowser opened:
                    Console.WriteLine();
                    Console.WriteLine("A Google Photos picker is opening in your browser.");
                    Console.WriteLine("Select ALL photos you STILL have in Google Photos for the range you're");
                    Console.WriteLine("cleaning up (tip: on photos.google.com you can select a whole day at once),");
                    Console.WriteLine("then return here — this tool continues automatically once you're done.");
                    Console.WriteLine();
                    Console.WriteLine("If the browser didn't open, paste this URL manually:");
                    Console.WriteLine($"  {opened.PickerUri}");
                    Console.WriteLine();
                    Console.Write("Waiting for you to finish selecting photos");
                    break;
                case PickerProgress.StillWaitingForDone:
                    Console.Write(".");
                    break;
                case PickerProgress.PickedItemsRead read:
                    if (!picked)
                    {
                        Console.WriteLine(" done.");
                        picked = true;
                    }
                    if (read.CountSoFar - lastReported >= 50)
                    {
                        Console.Write($"\rReading picked photos... {read.CountSoFar} items");
                        lastReported = read.CountSoFar;
                    }
                    break;
            }
        });

        googleTimestamps = await pickerClient.PickTimestampsAsync(http, progress);
        Console.WriteLine($"\rReading picked photos... done ({googleTimestamps.Count} items).    ");
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"\nERROR: Failed to read picked Google Photos: {ex.Message}");
        return 1;
    }

    // Persist for subsequent review/stage/delete runs (on by default).
    if (effectiveCache is not null)
    {
        try
        {
            PickCache.Save(effectiveCache, new PickCacheData(DateTimeOffset.UtcNow, fromDate, toDate, googleTimestamps));
            Console.WriteLine($"Cached {googleTimestamps.Count} Google timestamps to: {effectiveCache} (reused on the next run; --repick to refresh)");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"(Warning: could not write cache {effectiveCache}: {ex.Message})");
        }
    }
}

// ---------------------------------------------------------------------------
// Step 2: Scan the target folder, then apply date range filter
// ---------------------------------------------------------------------------

ISyncTarget target = SyncTargets.Create(new TargetSettings(targetDisplayName, targetFolder));

Console.Write($"Scanning {target.DisplayName} folder... ");
List<PhotoFile> targetPhotos;
try
{
    var all = target.Scan(fromDate, toDate);

    // Apply date range: iPhone files outside the range are excluded entirely
    // (the user is only interested in that window).
    if (fromDate.HasValue || toDate.HasValue)
    {
        targetPhotos = DateRangeFilter.KeepPhotosCapturedInRange(all, fromDate, toDate);

        var excluded = all.Count - targetPhotos.Count;
        Console.WriteLine($"{all.Count} files found, {excluded} outside date range filtered out.");
    }
    else
    {
        targetPhotos = all;
        Console.WriteLine($"{targetPhotos.Count} files found.");
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine($"\nERROR: {ex.Message}");
    return 1;
}

// ---------------------------------------------------------------------------
// Step 3: Match
// ---------------------------------------------------------------------------

Console.WriteLine("Matching photos...");
var result = DateRangeFilter.SetAsideGuessedPhotosNearTheEdges(
    PhotoMatcher.Match(googleTimestamps, targetPhotos, photos: cameras,
        timestampsAtAnyOffset: googleTimestamps.Concat(keptAtAnyOffsetToo),
        keptClockTimesWithoutZone: keptClockTimesWithoutZone,
        keptVideoTimestamps: keptVideoTimestamps,
        keptVideoClockTimesWithoutZone: keptVideoClockTimesWithoutZone), fromDate, toDate);

// ---------------------------------------------------------------------------
// Step 4: Report
// ---------------------------------------------------------------------------

Console.WriteLine();
Console.WriteLine("=== RESULTS ===");
Console.WriteLine($"  Date range            : {rangeLabel}");
Console.WriteLine($"  {cameras switch { PhotoFilter.IphoneOnly => "iPhone photos scanned", PhotoFilter.Phones => "Phone photos scanned ", _ => "Photos scanned       " }} : {result.Matched.Count + result.Unmatched.Count}");
Console.WriteLine($"  Skipped               : {result.Skipped.Count}");
Console.WriteLine($"  Matched (keep)        : {result.Matched.Count}");
Console.WriteLine($"  Unmatched (candidates): {result.Unmatched.Count}");
Console.WriteLine();

if (result.Unmatched.Count > 0)
{
    Console.WriteLine(useSourceFolder
        ? "Files NOT found in the library folder (candidates for removal):"
        : "Files NOT found in Google Photos (candidates for removal):");
    Console.WriteLine(new string('-', 80));
    Console.WriteLine($"{"#",-5} {"Timestamp (UTC)",-22} {"Source",-10} {"File Name"}");
    Console.WriteLine(new string('-', 80));

    int idx = 1;
    foreach (var photo in result.Unmatched.OrderByDescending(p => p.Timestamp))
    {
        var ts = photo.Timestamp.HasValue
            ? photo.Timestamp.Value.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            : "(unknown)";
        Console.WriteLine($"{idx,-5} {ts,-22} {photo.TimestampSource ?? "?",-10} {photo.FileName}");
        idx++;
    }
    Console.WriteLine(new string('-', 80));
}
else
{
    Console.WriteLine("No unmatched files — nothing to delete.");
}

// Optional CSV export
if (outputCsv is not null)
{
    CandidateCsv.WriteNewestFirst(outputCsv, result.Unmatched);
    Console.WriteLine($"\nCSV report saved to: {outputCsv}");
}

// HTML report: explicit via --report, or automatic on a dry run (unless --no-report).
if (wantHtml || (dryRun && !noReport))
{
    var htmlPath = outputHtml ?? $"{DefaultLabel(fromDate, toDate)}.html";
    Console.Write("Generating HTML report (decoding HEIC thumbnails)... ");
    HtmlReportGenerator.Write(htmlPath, result, target.DisplayName, target.FolderPath, fromDate, toDate, cameras);
    Console.WriteLine("done.");
    Console.WriteLine($"HTML report saved to: {Path.GetFullPath(htmlPath)}");
    // The report is a local file with no Google login — always use the default browser.
    if (!BrowserLauncher.Open(Path.GetFullPath(htmlPath)))
        Console.Error.WriteLine("(Could not auto-open the report; open it manually.)");
}

if (result.Unmatched.Count == 0)
    return 0;

// ---------------------------------------------------------------------------
// Step 5: Act (stage or delete)
// ---------------------------------------------------------------------------

if (dryRun)
{
    Console.WriteLine("\nDry run complete. No files were moved or deleted.");
    if (result.Unmatched.Count > 0)
        PrintNextSteps(targetName, targetFolder, cameras, fromDate, toDate, useTakeout || useSourceFolder ? null : effectiveCache, stageFolder, takeoutPaths, sourceFolder);
    return 0;
}

if (wantStage)
{
    var stageDir = Path.GetFullPath(stageFolder ?? $"_staged_{DefaultLabel(fromDate, toDate)}");
    if (FileActions.IsSameOrInside(stageDir, target.FolderPath))
    {
        Console.Error.WriteLine($"ERROR: {FileActions.StageFolderInsideTarget}: {stageDir}");
        Console.Error.WriteLine("Pass --stage with a folder outside the target's folder.");
        return 1;
    }
    Console.WriteLine($"\nAbout to MOVE {result.Unmatched.Count} file(s) to: {stageDir}");
    if (!assumeYes)
    {
        Console.Write("Continue? (yes/no): ");
        if (!ConfirmYes()) { Console.WriteLine("Aborted."); return 0; }
    }

    var staged = FileActions.MoveToStageFolder(result.Unmatched, stageDir, target.FolderPath);
    foreach (var failure in staged.Failures)
        Console.Error.WriteLine($"  FAILED to move {failure.Photo.FileName}: {failure.Reason}");
    var failed = staged.Failures.Count;
    Console.WriteLine($"Moved {staged.SucceededCount} file(s) to: {stageDir} {(failed > 0 ? $"({failed} failed)" : "")}");
    Console.WriteLine("Review that folder, then delete it manually when satisfied.");
    return 0;
}

if (deleteMode)
{
    Console.WriteLine($"\nAbout to PERMANENTLY DELETE {result.Unmatched.Count} file(s).");
    Console.WriteLine("This cannot be undone! Review the report first (run without --delete), or use --stage to move them instead.");
    if (FileActions.IsNetworkFolder(targetFolder))
        Console.WriteLine("On a network folder they can only be restored from the NAS's own recycle bin (#recycle on Synology, @Recycle on QNAP), if it's on for this shared folder.");
    if (assumeYes)
    {
        Console.WriteLine("--yes given: skipping confirmation.");
    }
    else
    {
        Console.Write("Type \"DELETE\" to confirm: ");
        var input = Console.ReadLine()?.Trim();
        if (input != "DELETE") { Console.WriteLine("Aborted."); return 0; }
    }

    var deleted = FileActions.DeletePermanently(result.Unmatched);
    foreach (var failure in deleted.Failures)
        Console.Error.WriteLine($"  FAILED to delete {failure.Photo.FileName}: {failure.Reason}");
    var failed = deleted.Failures.Count;
    Console.WriteLine($"Deleted {deleted.SucceededCount} file(s). {(failed > 0 ? $"{failed} failed." : "")}");
    return 0;
}

return 0;

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

static DateOnly ParseDateArg(string value, string argName, bool startOfMonth)
{
    // Accept "YYYY-MM" (expand to first/last day) or "YYYY-MM-DD"
    if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var full))
        return full;

    if (DateOnly.TryParseExact(value, "yyyy-MM", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var month))
    {
        return startOfMonth
            ? new DateOnly(month.Year, month.Month, 1)
            : new DateOnly(month.Year, month.Month,
                DateTime.DaysInMonth(month.Year, month.Month));
    }

    Console.Error.WriteLine($"ERROR: {argName} value \"{value}\" is not a valid date. Use YYYY-MM or YYYY-MM-DD.");
    Environment.Exit(1);
    return default;
}

static string DescribeRange(DateOnly? from, DateOnly? to) => (from, to) switch
{
    (not null, not null) => $"{from:yyyy-MM-dd} – {to:yyyy-MM-dd}",
    (not null, null)     => $"from {from:yyyy-MM-dd}",
    (null, not null)     => $"up to {to:yyyy-MM-dd}",
    _                    => "entire library"
};

static void PrintHelp()
{
    Console.WriteLine("""
        PhotoRecull — Remove backed-up iPhone photos that you already deleted
        from Google Photos, from any folder they're backed up to

        USAGE:
          dotnet run --project src/PhotoRecull.Cli -- --path <folder> [options] <mode>

        REQUIRED:
          --path <folder>         The folder your iPhone photos are backed up to,
                                  read with its subfolders: the OneDrive Camera
                                  Roll (C:\Users\you\OneDrive\Pictures\Camera Roll),
                                  a NAS folder such as Synology Photos' backup
                                  (\\nas\home\Photos\MobileBackup\iPhone), or any
                                  other folder File Explorer can open

        TARGET:
          --target <name>         What messages call the folder. Default: told
                                  from the folder (OneDrive, Synology Photos, the
                                  NAS's name, or the folder's own name).
          --onedrive <folder>     Same as --target onedrive --path <folder>
          --cameras <which>       Which photos to match: iphone (the default),
                                  phones (iPhone and Android) or all (any phone
                                  or camera). The others are skipped and left
                                  alone. A photo saved without its time zone is
                                  only a candidate when no picked photo could be
                                  it in any time zone.
          --all-cameras           Same as --cameras all

        DATE RANGE (optional — process one month at a time):
          --from <date>           Start date: YYYY-MM or YYYY-MM-DD
          --to   <date>           End date:   YYYY-MM or YYYY-MM-DD
                                  When using YYYY-MM, --from expands to the 1st
                                  and --to expands to the last day of the month.
                                  NOTE: this filters the target side only. The
                                  Google Photos Picker has no date filter, so in
                                  the browser you must select every photo that
                                  still exists in Google Photos for this range.
          Examples:
            --from 2024-01 --to 2024-01        all of January 2024
            --from 2023-06-01 --to 2023-06-30  same, explicit days
            --from 2022-01 --to 2022-12        all of 2022

        AUTHENTICATION:
          --credentials <file>   Path to Google OAuth credentials JSON
                                 (default: credentials.json in current directory)
          --browser <name|path>  Browser used for Google sign-in and the picker:
                                 chrome, edge, firefox, an executable name, or a
                                 full path. Default: system default. Use this to
                                 sign in to Google via a browser other than your
                                 default (e.g. --browser chrome). The HTML report
                                 always opens in your default browser.

        MODE (default: dry run):
          (no mode flag)         Dry run — show candidates and write the report;
                                 change nothing. This is the default.
          --dry-run              Explicit dry run (same as the default).
          --stage [dir]          Move candidates to a folder for manual review.
                                 Folder is optional; defaults to _staged_<range>
                                 (e.g. _staged_2026-08).
          --delete               Permanently delete candidates (requires confirmation)
          --yes, --force         Skip the confirmation prompt for --stage/--delete

        GOOGLE TAKEOUT (instead of picking — your whole library at once):
          --takeout <path>       A Google Takeout export of Google Photos: one of
                                 its .zip files, read without extracting, or the
                                 folder with them or it was extracted to. Repeat
                                 for every .zip, or give their folder once. Replaces the Photos Picker:
                                 no sign-in, and no photos to select. Every photo
                                 in it counts as kept, so any date range can be
                                 cleaned up from one export. Files that can't be
                                 read are listed, to retry, skip or cancel.
                                 (takeout.google.com: choose Google Photos, .zip)

        LIBRARY FOLDER (instead of Google Photos — e.g. iCloud Photos):
          --source-folder <path> The folder of the library you keep, read with its
                                 subfolders: the folder iCloud for Windows keeps
                                 in sync with iCloud Photos, or any library you
                                 curate. Every photo in it counts as kept, from
                                 any camera; a photo without a time zone keeps
                                 any copy that could be it, in any time zone.
                                 It can't be the backup folder, or inside it.

        PICKER CACHE (on by default — pick once, then review/stage/delete offline):
          By default the pick is saved to <range>.json (e.g. 2026-08.json) and
          reused automatically on later runs, so the picker and Google sign-in
          are skipped. This means the very next command (e.g. --stage) reuses
          your selection with no re-picking.
          --cache <file.json>    Override the cache file path.
          --repick               Ignore the cache and open the picker again,
                                 overwriting it (use when Google Photos changed).
          --no-cache             Don't save or reuse a cache (pick every run).

        OUTPUT:
          --report [file.html]   Generate a visual HTML review (thumbnails).
                                 Generated automatically on --dry-run; file is
                                 optional and defaults to <range>.html
                                 (e.g. 2026-08.html). Opens in your default browser.
          --no-report            Don't generate the automatic dry-run report.
          --output <file.csv>    Write candidates list to CSV
          --help                 Show this help
        """);
}

// What the export holds, by type, so a .zip left out or a type not read is noticed.
static void PrintTakeoutFiles(TakeoutRead takeout)
{
    static string List(IEnumerable<TakeoutFileType> types) =>
        string.Join(", ", types.Select(t => $"{t.Count} {(t.Name.Length > 0 ? t.Name : "without an extension")}"));

    Console.WriteLine($"  Files analyzed in Google Photos' folder: {takeout.FilesAnalyzed}");
    if (takeout.PhotosAndVideos.Count > 0)
        Console.WriteLine($"    Photos and videos       : {List(takeout.PhotosAndVideos)}");
    Console.WriteLine($"    Details (JSON)          : {takeout.JsonFiles}");
    if (takeout.SkippedTypes.Count > 0)
        Console.WriteLine($"    Skipped, not supported  : {List(takeout.SkippedTypes)}");
    if (takeout.OtherProductsFiles > 0)
        Console.WriteLine($"  Other Google products' files, not used: {takeout.OtherProductsFiles}");
    if (takeout.Problems.Count > 0)
        Console.WriteLine($"  WARNING: skipped {takeout.Problems.Count} that couldn't be read. Copies of photos in them may be listed for removal.");
}

static void PrintTakeoutProblems(IReadOnlyList<TakeoutProblem> problems)
{
    const int Shown = 10;
    Console.WriteLine();
    Console.WriteLine($"Couldn't read {problems.Count} of the export's files:");
    foreach (var problem in problems.Take(Shown))
        Console.WriteLine($"  {problem.Name}{Environment.NewLine}    {problem.Reason}");
    if (problems.Count > Shown)
        Console.WriteLine($"  ... and {problems.Count - Shown} more");
    Console.WriteLine("If you skip them, the photos in them look deleted from Google Photos, so their copies may be listed for removal.");
}

static bool ConfirmYes()
{
    var input = Console.ReadLine()?.Trim().ToLowerInvariant();
    return input is "yes" or "y";
}

// A filesystem-safe label derived from the date range, used to name the
// default staging folder and HTML report (e.g. "2026-08", "2026-08-03_2026-08-09").
static string DefaultLabel(DateOnly? from, DateOnly? to) => (from, to) switch
{
    (not null, not null) when IsWholeMonth(from.Value, to.Value) => $"{from:yyyy-MM}",
    (not null, not null) => $"{from:yyyy-MM-dd}_{to:yyyy-MM-dd}",
    (not null, null)     => $"from-{from:yyyy-MM-dd}",
    (null, not null)     => $"upto-{to:yyyy-MM-dd}",
    _                    => "all",
};

static bool IsWholeMonth(DateOnly from, DateOnly to) =>
    from.Day == 1 && from.Year == to.Year && from.Month == to.Month
    && to.Day == DateTime.DaysInMonth(to.Year, to.Month);

// After a dry run, print the exact command to move the candidates to staging.
static void PrintNextSteps(string? targetName, string targetFolder, PhotoFilter cameras, DateOnly? from, DateOnly? to,
    string? effectiveCache, string? stageFolder, List<string> takeoutPaths, string? sourceFolder)
{
    var stageDir = stageFolder ?? $"_staged_{DefaultLabel(from, to)}";

    string BaseCmd()
    {
        var c = "dotnet run --project src/PhotoRecull.Cli --"
            + (targetName is not null ? $" --target \"{targetName}\"" : "")
            + $" --path \"{targetFolder}\""
            + cameras switch { PhotoFilter.Phones => " --cameras phones", PhotoFilter.All => " --cameras all", _ => "" };
        if (from.HasValue) c += $" --from {from:yyyy-MM-dd}";
        if (to.HasValue)   c += $" --to {to:yyyy-MM-dd}";
        foreach (var takeout in takeoutPaths) c += $" --takeout \"{takeout}\"";
        if (sourceFolder is not null) c += $" --source-folder \"{sourceFolder}\"";
        if (effectiveCache is not null) c += $" --cache \"{effectiveCache}\"";
        return c;
    }

    Console.WriteLine();
    Console.WriteLine("Next steps:");
    Console.WriteLine("  Move the candidates to a staging folder for review:");
    Console.WriteLine($"    {BaseCmd()} --stage \"{stageDir}\"");
    Console.WriteLine("  Or delete them permanently (irreversible; add --yes to skip the prompt):");
    Console.WriteLine($"    {BaseCmd()} --delete");
    Console.WriteLine(sourceFolder is not null
        ? "  Both read the library folder again — no picking."
        : takeoutPaths.Count > 0
        ? "  Both read the same Google Takeout export again — no picking."
        : effectiveCache is not null
        ? $"  Both reuse the cached pick in {effectiveCache} — no re-picking (use --repick to refresh)."
        : "  (you used --no-cache, so these re-open the picker; drop --no-cache to reuse the pick.)");
}

static PhotoFilter? ParseCameras(string value) => value.ToLowerInvariant() switch
{
    "iphone" or "iphones" => PhotoFilter.IphoneOnly,
    "phones" or "phone" => PhotoFilter.Phones,
    "all" => PhotoFilter.All,
    _ => null,
};
