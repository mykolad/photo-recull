using System.IO.Compression;
using PhotoRecull.Core;

namespace PhotoRecull.Tests;

public class GoogleTakeoutTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("photorecull-takeout-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static readonly DateTimeOffset Taken = new(2026, 10, 25, 9, 23, 23, TimeSpan.Zero);

    // Each item has its own Google Photos link unless one is given (an album's copy of a
    // photo has the same link), or none at all with url: "".
    private static string Sidecar(string title, DateTimeOffset taken, bool trashed = false, string? url = null) => $$"""
        {
          "title": "{{title}}",
          "description": "",
          "creationTime": { "timestamp": "{{taken.AddDays(1).ToUnixTimeSeconds()}}", "formatted": "" },
          "photoTakenTime": { "timestamp": "{{taken.ToUnixTimeSeconds()}}", "formatted": "" }{{(url == "" ? "" : $",\n  \"url\": \"{url ?? $"https://photos.google.com/photo/{Guid.NewGuid():N}"}\"")}}{{(trashed ? ",\n  \"trashed\": true" : "")}}
        }
        """;

    private string Write(string relativePath, string content)
    {
        var path = Path.Combine(_folder, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private string Zip(string name, params (string Entry, string Content)[] files)
    {
        var path = Path.Combine(_folder, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, content) in files)
        {
            using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
            writer.Write(content);
        }
        return path;
    }

    [Fact]
    public void Folder_ReadsEveryPhotosTakenTime_AsUtc()
    {
        Write("Takeout/Google Photos/Photos from 2026/IMG_4821.HEIC.json", Sidecar("IMG_4821.HEIC", Taken));
        Write("Takeout/Google Photos/Photos from 2026/IMG_4822.MOV.supplemental-metadata.json", Sidecar("IMG_4822.MOV", Taken.AddMinutes(5)));

        var read = new GoogleTakeout([_folder]).Read();

        Assert.Equal([Taken, Taken.AddMinutes(5)], read.Timestamps.Order());
        Assert.Equal(2, read.SidecarsRead);
        Assert.Equal(TimeSpan.Zero, read.Timestamps[0].Offset);
    }

    [Fact]
    public void AnAlbumsCopy_CountsOnce_ByItsGooglePhotosLink()
    {
        const string link = "https://photos.google.com/photo/AF1Qip-4821";
        Write("Takeout/Google Photos/Photos from 2026/IMG_4821.HEIC.json", Sidecar("IMG_4821.HEIC", Taken, url: link));
        Write("Takeout/Google Photos/Holiday/IMG_4821.HEIC.json", Sidecar("IMG_4821.HEIC", Taken, url: link));
        Write("Takeout/Google Photos/Photos from 2026/IMG_4823.HEIC.json", Sidecar("IMG_4823.HEIC", Taken));

        var read = new GoogleTakeout([_folder]).Read();

        Assert.Equal([Taken, Taken], read.Timestamps);
    }

    [Fact]
    public void TwoItemsWithTheSameNameAndSecond_BothCount()
    {
        // Two cameras' IMG_0001.JPG taken in the same second are two items in Google Photos:
        // counting them once would let only one of their copies stay.
        Write("Takeout/Google Photos/Photos from 2026/IMG_0001.JPG.json", Sidecar("IMG_0001.JPG", Taken));
        Write("Takeout/Google Photos/Photos from 2026/IMG_0001(1).JPG.json", Sidecar("IMG_0001.JPG", Taken));

        Assert.Equal([Taken, Taken], new GoogleTakeout([_folder]).Read().Timestamps);
    }

    [Fact]
    public void SidecarsWithoutALink_EachCount()
    {
        Write("Takeout/Google Photos/Photos from 2026/IMG_1.HEIC.json", Sidecar("IMG_1.HEIC", Taken, url: ""));
        Write("Takeout/Google Photos/Holiday/IMG_1.HEIC.json", Sidecar("IMG_1.HEIC", Taken, url: ""));

        Assert.Equal([Taken, Taken], new GoogleTakeout([_folder]).Read().Timestamps);
    }

    [Fact]
    public void PhotosFromBefore1970_AreRead()
    {
        var old = new DateTimeOffset(1965, 7, 4, 15, 30, 0, TimeSpan.Zero);
        Write("Takeout/Google Photos/Photos from 1965/scan.jpg.json", Sidecar("scan.jpg", old));

        Assert.Equal([old], new GoogleTakeout([_folder]).Read().Timestamps);
    }

    [Fact]
    public void UnreadableJson_IsAProblem_NamingTheFile_AndRetryReadsItOnceItIsRight()
    {
        Write("Takeout/Google Photos/Photos from 2026/IMG_1.HEIC.json", Sidecar("IMG_1.HEIC", Taken));
        Write("Takeout/Google Photos/Photos from 2026/IMG_2.HEIC.json", "{ \"title\": \"IMG_2.HEIC\", \"photoTak");
        var takeout = new GoogleTakeout([_folder]);

        var read = takeout.Read();

        Assert.Equal([Taken], read.Timestamps);
        var problem = Assert.Single(read.Problems);
        // The file name, not the whole path: Windows lists it with \ where the test wrote /.
        Assert.Contains("IMG_2.HEIC.json", problem.Name);
        Assert.False(problem.IsWholeSource);

        Write("Takeout/Google Photos/Photos from 2026/IMG_2.HEIC.json", Sidecar("IMG_2.HEIC", Taken.AddHours(1)));
        var retried = takeout.Read();

        Assert.Empty(retried.Problems);
        Assert.Equal([Taken, Taken.AddHours(1)], retried.Timestamps.Order());
    }

    [Fact]
    public void AnUnreadableCaptureTime_IsAProblem()
    {
        Write("Takeout/Google Photos/Photos from 2026/IMG_1.HEIC.json", """{ "title": "IMG_1.HEIC", "photoTakenTime": { "timestamp": "soon" } }""");
        Write("Takeout/Google Photos/Photos from 2026/IMG_2.HEIC.json", Sidecar("IMG_2.HEIC", Taken));

        Assert.Contains("IMG_1.HEIC.json", Assert.Single(new GoogleTakeout([_folder]).Read().Problems).Name);
    }

    [Fact]
    public void OtherGoogleProductsUnreadableJson_IsNoProblem_WhicheverZipComesFirst()
    {
        // Takeout writes an empty .json for a Maps list with nothing in it.
        var maps = Zip("takeout-001.zip", ("Takeout/Maps/Requests.json", "\n"), ("Takeout/Fit/Walk.tcx", "<x/>"));
        var photos = Zip("takeout-002.zip", ("Takeout/Google Фото/Photos from 2026/IMG_1.HEIC.json", Sidecar("IMG_1.HEIC", Taken)));

        var read = new GoogleTakeout([maps, photos]).Read();

        Assert.Empty(read.Problems);
        Assert.Equal([Taken], read.Timestamps);
        Assert.Equal(2, read.OtherProductsFiles);
        Assert.Equal(1, read.FilesAnalyzed);
    }

    [Fact]
    public void PhotosAddedToMaps_ArentGooglePhotos()
    {
        // Maps exports them with the same sidecars, but without a Google Photos link.
        Write("Takeout/Maps/Photos and videos/2026-10-25.jpg.json", Sidecar("2026-10-25.jpg", Taken, url: ""));
        Write("Takeout/Maps/Requests.json", "\n");
        Write("Takeout/Google Photos/Photos from 2026/IMG_1.HEIC.json", Sidecar("IMG_1.HEIC", Taken.AddHours(1)));

        var read = new GoogleTakeout([_folder]).Read();

        Assert.Empty(read.Problems);
        Assert.Equal([Taken.AddHours(1)], read.Timestamps);
        Assert.Equal(1, read.SidecarsRead);
        Assert.Equal(2, read.OtherProductsFiles);
    }

    [Fact]
    public void DamagedGooglePhotosJson_InAZipWithNoOtherPhotos_IsStillAProblem()
    {
        var damaged = Zip("takeout-001.zip", ("Takeout/Google Фото/Holiday/IMG_2.HEIC.json", "{"));
        var photos = Zip("takeout-002.zip", ("Takeout/Google Фото/Photos from 2026/IMG_1.HEIC.json", Sidecar("IMG_1.HEIC", Taken)));

        Assert.Contains("takeout-001.zip", Assert.Single(new GoogleTakeout([damaged, photos]).Read().Problems).Name);
    }

    [Fact]
    public void GooglePhotosItemsWithoutATime_StillTellItsFolderFromMaps()
    {
        Write("Takeout/Maps/Photos and videos/2026-10-25.jpg.json", Sidecar("2026-10-25.jpg", Taken, url: ""));
        Write("Takeout/Google Photos/Photos from 1970/scan.jpg.json", Sidecar("scan.jpg", DateTimeOffset.UnixEpoch));

        var read = new GoogleTakeout([_folder]).Read();

        Assert.Empty(read.Timestamps);
        Assert.Equal(1, read.JsonFiles);
        Assert.Equal(1, read.OtherProductsFiles);
    }

    [Fact]
    public void WhenEveryGooglePhotosJsonIsDamaged_MapsPhotosDontHideIt()
    {
        Write("Takeout/Maps/Photos and videos/2026-10-25.jpg.json", Sidecar("2026-10-25.jpg", Taken, url: ""));
        Write("Takeout/Google Photos/Photos from 2026/IMG_1.HEIC.json", "{");

        Assert.Contains("IMG_1.HEIC.json", Assert.Single(new GoogleTakeout([_folder]).Read().Problems).Name);
    }

    [Theory]
    [InlineData("Takeout/Photos from 2026", "Takeout/Photos from 2025")] // Google Photos' folder, renamed
    [InlineData("Takeout/Google Photos/Photos from 2026", "Takeout/Google Photos/Takeout")] // an album of that name
    [InlineData("Takeout/one/Takeout/Google Photos/Photos from 2026", "Takeout/two/Takeout/Google Photos/Photos from 2025")]
    public void DamagedGooglePhotosJson_IsAProblem_WhateverFoldersAreNamedTakeout(string goodFolder, string damagedFolder)
    {
        Write($"{goodFolder}/IMG_1.HEIC.json", Sidecar("IMG_1.HEIC", Taken));
        Write($"{damagedFolder}/IMG_2.HEIC.json", "{");

        Assert.Contains("IMG_2.HEIC.json", Assert.Single(new GoogleTakeout([_folder]).Read().Problems).Name);
    }

    [Fact]
    public void DamagedGooglePhotosJson_IsAProblem_BesidePhotosMovedOutOfTakeoutsFolder()
    {
        Write("moved/Photos from 2026/IMG_1.HEIC.json", Sidecar("IMG_1.HEIC", Taken));
        var damaged = Zip("takeout-002.zip", ("Takeout/Google Photos/Photos from 2025/IMG_2.HEIC.json", "{"));

        var read = new GoogleTakeout([Path.Combine(_folder, "moved"), damaged]).Read();

        Assert.Contains("IMG_2.HEIC.json", Assert.Single(read.Problems).Name);
    }

    [Fact]
    public void AZipWithFilesOutsideAnyFolder_IsRead()
    {
        var zip = Zip("photos.zip", ("README", "x"), ("IMG_1.HEIC.json", Sidecar("IMG_1.HEIC", Taken)));

        var read = new GoogleTakeout([zip]).Read();

        Assert.Empty(read.Problems);
        Assert.Equal([Taken], read.Timestamps);
        Assert.Equal(2, read.FilesAnalyzed);
    }

    [Fact]
    public void ACancelledRead_StopsBeforeTheNextSource()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            new GoogleTakeout([Path.Combine(_folder, "gone.zip")]).Read(cancellationToken: cancelled.Token));
    }

    [Fact]
    public void UnreadableJson_WhoseProductCantBeTold_IsAProblem()
    {
        // Google Photos' folder moved out of Takeout's.
        Write("Photos from 2026/IMG_1.HEIC.json", Sidecar("IMG_1.HEIC", Taken));
        Write("Photos from 2026/IMG_2.HEIC.json", "{");

        Assert.Single(new GoogleTakeout([_folder]).Read().Problems);
    }

    [Fact]
    public void AZipThatIsNotAvailable_IsAProblem_AndRetryAddsItsPhotosOnce()
    {
        var first = Zip("takeout-001.zip", ("Takeout/Google Photos/Photos from 2026/IMG_1.HEIC.json", Sidecar("IMG_1.HEIC", Taken)));
        var second = Zip("takeout-002.zip", ("Takeout/Google Photos/Photos from 2026/IMG_2.HEIC.json", Sidecar("IMG_2.HEIC", Taken.AddHours(1))));
        File.Move(second, second + ".gone");
        var takeout = new GoogleTakeout([first, second]);

        var read = takeout.Read();

        var problem = Assert.Single(read.Problems);
        Assert.Equal(second, problem.Name);
        Assert.True(problem.IsWholeSource);
        Assert.Equal([Taken], read.Timestamps);

        File.Move(second + ".gone", second);
        read = takeout.Read();

        Assert.Empty(read.Problems);
        Assert.Equal([Taken, Taken.AddHours(1)], read.Timestamps.Order());
    }

    [Fact]
    public void AZipThatCantBeOpened_IsAProblem_AndReadingAgainNeverCountsItTwice()
    {
        // Photos without a link, which nothing else would keep from counting twice.
        var zip = Zip("takeout-001.zip",
            ("Takeout/Google Photos/Photos from 2026/IMG_1.HEIC.json", Sidecar("IMG_1.HEIC", Taken, url: "")),
            ("Takeout/Google Photos/Photos from 2026/IMG_2.HEIC.json", Sidecar("IMG_2.HEIC", Taken.AddHours(1), url: "")));
        using var locked = new FileStream(zip, FileMode.Open, FileAccess.Read, FileShare.None);
        var takeout = new GoogleTakeout([zip]);

        Assert.True(Assert.Single(takeout.Read().Problems).IsWholeSource);
        locked.Dispose();

        Assert.Equal(2, takeout.Read().Timestamps.Count);
        Assert.Equal(2, takeout.Read().Timestamps.Count);
    }

    private sealed class Reports : List<TakeoutProgress>, IProgress<TakeoutProgress>
    {
        public void Report(TakeoutProgress value) => Add(value);
    }

    [Fact]
    public void Progress_CountsTheZipFilesOfAFolder_AndOnRetryOnlyThoseReadAgain()
    {
        Zip("takeout-001.zip", ("Takeout/Google Photos/Photos from 2026/IMG_1.HEIC.json", Sidecar("IMG_1.HEIC", Taken)));
        Zip("takeout-002.zip", ("Takeout/Google Photos/Photos from 2026/IMG_2.HEIC.json", Sidecar("IMG_2.HEIC", Taken)));
        var damaged = Write("takeout-003.zip", "not a zip");
        var takeout = new GoogleTakeout([_folder]);
        var reports = new Reports();

        takeout.Read(reports);

        Assert.Equal([0, 1, 2, 3], reports.Where(r => r.Zips == 3).Select(r => r.ZipsRead).Distinct());
        Assert.Equal(1, reports[^1].Fraction);
        Assert.Equal(reports.Select(r => r.Fraction).Order(), reports.Select(r => r.Fraction));

        File.Delete(damaged);
        Zip("takeout-003.zip", ("Takeout/Google Photos/Photos from 2026/IMG_3.HEIC.json", Sidecar("IMG_3.HEIC", Taken)));
        reports.Clear();
        takeout.Read(reports);
        Assert.Equal((1, 1), (reports[^1].ZipsRead, reports[^1].Zips));
    }

    [Theory]
    // The day of the export isn't whole, nor is that of its last photo when nothing else tells.
    [InlineData("takeout-20261110T100000Z-001.zip", "2026-11-09")]
    [InlineData("takeout-20261110T100000Z-3-001.zip", "2026-11-09")]
    [InlineData("export.zip", "2026-10-24")]
    [InlineData("takeout-photos-001.zip", "2026-10-24")]
    public void LastWholeDay_IsBeforeTheExportWasMade(string zipName, string expected)
    {
        var zip = Zip(zipName, ("Takeout/Google Photos/Photos from 2026/IMG_1.HEIC.json", Sidecar("IMG_1.HEIC", Taken)));

        Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            new GoogleTakeout([zip]).Read().LastWholeDay(TimeZoneInfo.Utc));
    }

    [Theory]
    // Another product's later export says nothing about the photos.
    [InlineData("export.zip", "takeout-20261110T100000Z-001.zip", "Maps", "2026-10-24")]
    // Of two exports of photos, the earlier one tells, dated or not.
    [InlineData("export.zip", "takeout-20261110T100000Z-001.zip", "Google Photos", "2026-10-24")]
    [InlineData("takeout-20261103T100000Z-001.zip", "takeout-20261110T100000Z-001.zip", "Google Photos", "2026-11-02")]
    [InlineData("export.zip", "later export.zip", "Google Photos", "2026-10-24")]
    public void LastWholeDay_IsOfTheEarliestExportWithPhotos(string photosZip, string otherZip, string otherProduct, string expected)
    {
        var photos = Zip(photosZip, ("Takeout/Google Photos/Photos from 2026/IMG_1.HEIC.json", Sidecar("IMG_1.HEIC", Taken)));
        var other = Zip(otherZip, ($"Takeout/{otherProduct}/Photos/IMG_2.HEIC.json",
            Sidecar("IMG_2.HEIC", Taken.AddDays(9), url: otherProduct == "Maps" ? "" : null)));

        Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            new GoogleTakeout([photos, other]).Read().LastWholeDay(TimeZoneInfo.Utc));
    }

    [Fact]
    public void ADamagedZip_IsAProblem()
    {
        var damaged = Write("takeout-001.zip", "not a zip");

        Assert.True(Assert.Single(new GoogleTakeout([damaged]).Read().Problems).IsWholeSource);
    }

    [Fact]
    public void FilesAreCountedByType_InGooglePhotosFolderOnly()
    {
        Write("Takeout/Google Photos/Photos from 2026/IMG_1.HEIC.json", Sidecar("IMG_1.HEIC", Taken));
        Write("Takeout/Google Photos/Photos from 2026/IMG_1.HEIC", "");
        Write("Takeout/Google Photos/Photos from 2026/IMG_2.heic", "");
        Write("Takeout/Google Photos/Photos from 2026/IMG_2.MOV", "");
        Write("Takeout/Google Photos/Holiday/notes.html", "");
        Write("Takeout/Google Photos/Holiday/README", "");
        Write("Takeout/Drive/report.docx", "");
        Write("Takeout/archive_browser.html", "");

        var read = new GoogleTakeout([_folder]).Read();

        Assert.Equal([new("HEIC", 2), new("MOV", 1)], read.PhotosAndVideos);
        Assert.Equal(1, read.JsonFiles);
        Assert.Equal([new("", 1), new("HTML", 1)], read.SkippedTypes);
        Assert.Equal(2, read.OtherProductsFiles);
        Assert.Equal(6, read.FilesAnalyzed);
    }

    [Fact]
    public void TrashedPhotos_AlbumMetadataAndItemsWithoutATime_AreLeftOut()
    {
        Write("Takeout/Google Photos/Photos from 2026/IMG_1.HEIC.json", Sidecar("IMG_1.HEIC", Taken));
        Write("Takeout/Google Photos/Trash/IMG_2.HEIC.json", Sidecar("IMG_2.HEIC", Taken.AddHours(1), trashed: true));
        Write("Takeout/Google Photos/Holiday/metadata.json", """{ "title": "Holiday", "date": { "timestamp": "1700000000" } }""");
        Write("Takeout/Google Photos/Photos from 2026/IMG_3.HEIC.json", """{ "title": "IMG_3.HEIC", "photoTakenTime": { "timestamp": "0" } }""");

        var read = new GoogleTakeout([_folder]).Read();

        Assert.Equal([Taken], read.Timestamps);
        Assert.Equal(2, read.SidecarsRead);
        Assert.Equal(1, read.Trashed);
    }

    [Fact]
    public void ZipFiles_AreReadWithoutExtracting_AndTogetherWithFolders()
    {
        var zipPath = Path.Combine(_folder, "takeout-20261127T100000Z-001.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("Takeout/Google Photos/Photos from 2026/IMG_1.HEIC.json").Open()))
                writer.Write(Sidecar("IMG_1.HEIC", Taken));
            zip.CreateEntry("Takeout/Google Photos/Photos from 2026/IMG_1.HEIC");
        }
        var extracted = Path.Combine(_folder, "extracted");
        Write("extracted/Takeout/Google Photos/Photos from 2026/IMG_2.HEIC.json", Sidecar("IMG_2.HEIC", Taken.AddDays(1)));

        var read = new GoogleTakeout([zipPath, extracted]).Read();

        Assert.Equal([Taken, Taken.AddDays(1)], read.Timestamps.Order());
    }

    [Fact]
    public void AFolderWithTheZipFiles_ReadsThem_AndLeavesZipsInItsSubfoldersAlone()
    {
        Zip("takeout-001.zip", ("Takeout/Google Photos/Photos from 2026/IMG_1.HEIC.json", Sidecar("IMG_1.HEIC", Taken)));
        Zip("takeout-002.ZIP", ("Takeout/Google Photos/Photos from 2026/IMG_2.HEIC.json", Sidecar("IMG_2.HEIC", Taken.AddHours(1))));
        Write("Takeout/Drive/archive.zip", "not a zip");

        var read = new GoogleTakeout([_folder]).Read();

        Assert.Empty(read.Problems);
        Assert.Equal([Taken, Taken.AddHours(1)], read.Timestamps.Order());
        Assert.Equal(2, read.FilesAnalyzed);
    }

    [Fact]
    public void AZipGivenTwice_ByItsFolderAndOtherwiseSpelled_IsReadOnce()
    {
        var zip = Zip("takeout-001.zip", ("Takeout/Google Photos/Photos from 2026/IMG_1.HEIC.json", Sidecar("IMG_1.HEIC", Taken, url: "")));
        var spelledOtherwise = Path.Combine(_folder, ".", OperatingSystem.IsWindows() ? "TAKEOUT-001.zip" : "takeout-001.zip");

        var read = new GoogleTakeout([_folder, zip, spelledOtherwise]).Read();

        Assert.Equal([Taken], read.Timestamps);
        Assert.Equal(1, read.FilesAnalyzed);
    }

    [Fact]
    public void AFolderThatComesBack_IsReadWithItsZipFiles_OnRetry()
    {
        var folder = Path.Combine(_folder, "export");
        var takeout = new GoogleTakeout([folder]);
        Assert.True(Assert.Single(takeout.Read().Problems).IsWholeSource);

        Directory.CreateDirectory(folder);
        Zip("export/takeout-001.zip", ("Takeout/Google Photos/Photos from 2026/IMG_1.HEIC.json", Sidecar("IMG_1.HEIC", Taken, url: "")));

        Assert.Equal([Taken], takeout.Read().Timestamps);
        Assert.Equal([Taken], takeout.Read().Timestamps);
    }

    [Fact]
    public void APathThatIsNeitherAFolderNorAZip_Throws()
    {
        var tgz = Write("takeout-001.tgz", "");

        var error = Assert.Throws<FileNotFoundException>(() => new GoogleTakeout([tgz]).Read());
        Assert.Contains(".tgz", error.Message);
    }

    [Fact]
    public void TakeoutTimes_MatchLikeAPick()
    {
        // The burst kept one frame in Google Photos: the matcher keeps that frame and
        // marks the other, as it does with a pick.
        Write("Takeout/Google Photos/Photos from 2026/IMG_4821.HEIC.json", Sidecar("IMG_4821.HEIC", Taken));
        var kept = new PhotoFile("20261025_092323544_iOS.heic", "20261025_092323544_iOS.heic", Taken.AddMilliseconds(544), IsIphone: true, "filename");
        var deleted = new PhotoFile("20261025_092324102_iOS.heic", "20261025_092324102_iOS.heic", Taken.AddSeconds(1).AddMilliseconds(102), IsIphone: true, "filename");

        var result = PhotoMatcher.Match(new GoogleTakeout([_folder]).Read().Timestamps, [kept, deleted]);

        Assert.Equal([kept], result.Matched);
        Assert.Equal([deleted], result.Unmatched);
    }
}
