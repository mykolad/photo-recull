using PhotoRecull.Core.Storage;

namespace PhotoRecull.Tests;

// The revision of a file here is its text.
public sealed class WatchedFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("photorecull-watched-").FullName;

    private string Backup => Path.Combine(_folder, "backup.db");
    private string Kept => Path.Combine(_folder, "previous.db");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    // Each arrival comes in while one more of the files set aside is being looked at.
    private bool Replace(string? expected, bool keepsReplaced = false, params string[] arrivals)
    {
        var made = Backup + ".tmp";
        File.WriteAllText(made, "ours");
        var toArrive = new Queue<string>(arrivals);
        return WatchedFile.TryReplace(Backup, made, expected, path =>
        {
            var revision = File.ReadAllText(path);
            if (path != made && toArrive.TryDequeue(out var arrival))
                File.WriteAllText(Backup, arrival);
            return revision;
        }, keepsReplaced, Kept);
    }

    [Fact]
    public void TheOneSeen_IsReplaced()
    {
        File.WriteAllText(Backup, "seen");

        Assert.True(Replace("seen", keepsReplaced: true));

        Assert.Equal("ours", File.ReadAllText(Backup));
        Assert.Equal("seen", File.ReadAllText(Kept));
        Assert.Equal(2, Directory.GetFiles(_folder).Length);
    }

    [Theory]
    [InlineData("second")]
    [InlineData("third", "third")]
    public void TheNewestThatCameInUnseen_Stays(string staying, params string[] arrivals)
    {
        File.WriteAllText(Backup, "second");

        Assert.False(Replace("seen", arrivals: arrivals));

        Assert.Equal(staying, File.ReadAllText(Backup));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void OneThatCantBeRead_GoesBack()
    {
        File.WriteAllText(Backup, "unseen");
        var made = Backup + ".tmp";
        File.WriteAllText(made, "ours");

        Assert.Throws<IOException>(() => WatchedFile.TryReplace(Backup, made, "seen", _ => throw new IOException("Disk full"), keepsReplaced: false, Kept));

        Assert.Equal("unseen", File.ReadAllText(Backup));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void OneThatCantBePutBack_IsKept()
    {
        File.WriteAllText(Backup, "unseen");
        File.WriteAllText(Kept, "not chosen");
        var made = Backup + ".tmp";
        File.WriteAllText(made, "ours");
        FileStream? held = null;

        Assert.ThrowsAny<Exception>(() => WatchedFile.TryReplace(Backup, made, "seen", path =>
        {
            var revision = File.ReadAllText(path);
            if (path != made)
                held = new FileStream(Backup, FileMode.Open, FileAccess.Read, FileShare.None);
            return revision;
        }, keepsReplaced: false, Kept));
        held!.Dispose();

        Assert.Equal("unseen", File.ReadAllText(Assert.Single(Directory.GetFiles(_folder, "*.recovered-*"))));
        Assert.Equal("not chosen", File.ReadAllText(Kept));
    }
}
