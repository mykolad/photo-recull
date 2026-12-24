using PhotoRecull.Core.Settings;

namespace PhotoRecull.Core.Library;

// A photo in one act (the runs started together, one per backup it's on): its number
// in that act and how many of its copies the act moves or deletes.
public readonly record struct ActPhoto(int Number, int Copies);

public static class PhotosCompleted
{
    // Each file of one act, by path, as a copy of its photo, told by capture time as in Review.
    public static Dictionary<string, ActPhoto> NumberCopies(IReadOnlyList<(TargetSettings Target, PhotoFile Photo)> files)
    {
        var photoOfPath = new Dictionary<string, ActPhoto>(StringComparer.OrdinalIgnoreCase);
        foreach (var (number, copies) in TargetCopies.Group(files, f => f.Photo, f => f.Target).Index())
            foreach (var copy in copies)
                photoOfPath[copy.Photo.Path] = new ActPhoto(number, copies.Count);
        return photoOfPath;
    }

    // Per run of one act, the photos whose last copy it completed, so a photo on two
    // backups counts once. A photo with a copy still left (failed, or not reached before a
    // crash) isn't counted: the act that later completes it counts it, as its only copy.
    // Null when a file doesn't say its photo (saved before photos were recorded), where
    // each file stands for a photo.
    public static Dictionary<long, int>? PerRun(IReadOnlyList<(long RunId, ActPhoto? Photo, bool Succeeded)> filesInOrder)
    {
        if (filesInOrder.Any(f => f.Photo is null))
            return null;
        var perRun = filesInOrder.Select(f => f.RunId).Distinct().ToDictionary(id => id, _ => 0);
        foreach (var photo in filesInOrder.GroupBy(f => f.Photo!.Value.Number))
        {
            var done = photo.Where(f => f.Succeeded).ToList();
            if (done.Count > 0 && done.Count >= photo.First().Photo!.Value.Copies)
                perRun[done[^1].RunId]++;
        }
        return perRun;
    }
}
