namespace PhotoRecull.Core.Library;

/// <summary>A scan's photos, each with its copies, as Review shows them for each choice of cameras.</summary>
/// <remarks>
/// The choices can group copies differently: an edited copy that lost its camera is the iPhone
/// photo's copy under Everything, and isn't shown under iPhone.
/// </remarks>
public sealed class PhotosPerCameras
{
    private readonly Dictionary<PhotoFilter, List<PhotoFile>> _onePerPhoto;
    private readonly ILookup<string, IReadOnlyList<PhotoFile>> _groupsOfPath;

    public PhotosPerCameras(Func<PhotoFilter, IReadOnlyList<IReadOnlyList<PhotoFile>>> copiesOfEachPhoto)
    {
        var photos = Enum.GetValues<PhotoFilter>().ToDictionary(cameras => cameras, copiesOfEachPhoto);
        // Copies are all photos or all videos.
        _onePerPhoto = photos.ToDictionary(p => p.Key, p => p.Value.Select(copies => copies[0]).ToList());
        _groupsOfPath = photos.Values
            .SelectMany(groups => groups)
            .Where(group => group.Count > 1)
            .SelectMany(group => group.Select(copy => (copy.Path, Group: group)))
            .ToLookup(g => g.Path, g => g.Group, StringComparer.OrdinalIgnoreCase);
    }

    public int CountFor(PhotoFilter cameras, MediaFilter media = MediaFilter.PhotosAndVideos) => _onePerPhoto[cameras].Count(p => media.Includes(p));

    /// <summary>The given files and every copy of them that any choice of cameras shows.</summary>
    public ICollection<string> EveryCopyOf(IEnumerable<string> paths)
    {
        var copies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var toLookUp = new Queue<string>(paths);
        while (toLookUp.TryDequeue(out var path))
        {
            if (!copies.Add(path))
                continue;
            foreach (var copy in _groupsOfPath[path].SelectMany(group => group))
                toLookUp.Enqueue(copy.Path);
        }
        return copies;
    }
}
