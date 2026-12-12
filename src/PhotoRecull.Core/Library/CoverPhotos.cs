namespace PhotoRecull.Core.Library;

// The photos a cleanup's Library card shows: ones that stayed, so they still exist,
// spread evenly through the range by capture time. Videos are left out: only a
// photo's thumbnail is sure to decode.
public static class CoverPhotos
{
    public const int Count = 3;

    public static List<string> Pick(IEnumerable<PhotoFile> stayed)
    {
        var photos = stayed
            .Where(p => p.Timestamp is not null && !PhotoScanner.IsVideo(p.Path))
            .OrderBy(p => p.Timestamp)
            .ToList();
        if (photos.Count <= Count)
            return photos.Select(p => p.Path).ToList();
        // The middle of each of Count equal parts.
        return Enumerable.Range(0, Count)
            .Select(i => photos[(int)((i + 0.5) * photos.Count / Count)].Path)
            .ToList();
    }
}
