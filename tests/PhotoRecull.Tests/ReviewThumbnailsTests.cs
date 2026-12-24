using PhotoRecull.Core.Library;

namespace PhotoRecull.Tests;

public sealed class ReviewThumbnailsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("photorecull-thumbnails-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Thumbnails => Path.Combine(_folder, "review");

    private FileInfo Photo(string content)
    {
        var path = Path.Combine(_folder, "IMG_0001.HEIC");
        File.WriteAllText(path, content);
        return new FileInfo(path);
    }

    [Fact]
    public void ASavedThumbnail_IsFound_ByAnotherStart()
    {
        var cleanup = Guid.NewGuid();
        var photo = Photo("photo");
        Assert.Null(new ReviewThumbnails(Thumbnails, cleanup).Find(photo));

        new ReviewThumbnails(Thumbnails, cleanup).Save(photo, [1, 2, 3]);

        var again = new ReviewThumbnails(Thumbnails, cleanup);
        Assert.True(again.Has(photo));
        Assert.Equal([1, 2, 3], again.Find(photo));
        Assert.Single(Directory.GetFiles(Thumbnails, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void APhotoReplacedAtTheSamePath_IsDrawnAgain()
    {
        var thumbnails = new ReviewThumbnails(Thumbnails, Guid.NewGuid());
        thumbnails.Save(Photo("photo"), [1]);

        Assert.Null(thumbnails.Find(Photo("another photo")));
    }

    [Fact]
    public void OnlyCleanupsUnderReview_KeepTheirs()
    {
        var (underReview, done) = (Guid.NewGuid(), Guid.NewGuid());
        var photo = Photo("photo");
        new ReviewThumbnails(Thumbnails, underReview).Save(photo, [1]);
        new ReviewThumbnails(Thumbnails, done).Save(photo, [2]);

        ReviewThumbnails.DeleteAllExcept(Thumbnails, () => new HashSet<Guid> { underReview });

        Assert.True(new ReviewThumbnails(Thumbnails, underReview).Has(photo));
        Assert.False(new ReviewThumbnails(Thumbnails, done).Has(photo));
        Assert.Equal([underReview.ToString("N")], Directory.GetDirectories(Thumbnails).Select(Path.GetFileName));
    }

    [Fact]
    public void OneStillBeingDrawn_WhenTheyreDeleted_IsntSavedAfterwards()
    {
        var (underReview, discarded) = (Guid.NewGuid(), Guid.NewGuid());
        var photo = Photo("photo");
        var ofUnderReview = new ReviewThumbnails(Thumbnails, underReview);
        var ofDiscarded = new ReviewThumbnails(Thumbnails, discarded);

        ReviewThumbnails.DeleteAllExcept(Thumbnails, () => new HashSet<Guid> { underReview });
        ofUnderReview.Save(photo, [1]);
        ofDiscarded.Save(photo, [2]);

        Assert.True(ofUnderReview.Has(photo));
        Assert.False(ofDiscarded.Has(photo));
        var openedAgain = new ReviewThumbnails(Thumbnails, discarded);
        openedAgain.Save(photo, [3]);
        Assert.True(openedAgain.Has(photo));
    }
}
