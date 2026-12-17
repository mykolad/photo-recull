using PhotoRecull.Core;

namespace PhotoRecull.Tests;

public class AppSessionTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("photorecull-session-").FullName;

    private static readonly DateTimeOffset WindowsStarted = new(2026, 12, 17, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset FirstStart = WindowsStarted.AddHours(1);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private CrashedSession? Start(DateTimeOffset now, DateTimeOffset? windowsStarted = null) =>
        new AppSession(_folder).Start(now, processId: 42, "1.0.0", windowsStarted ?? WindowsStarted);

    private static Exception Thrown()
    {
        try
        {
            throw new InvalidOperationException(@"Can't show C:\Users\someone\secret.heic", new IOException("inner secret"));
        }
        catch (InvalidOperationException ex)
        {
            return ex;
        }
    }

    [Fact]
    public void TheFirstStart_AndOneAfterANormalEnd_TellOfNoCrash()
    {
        Assert.Null(Start(FirstStart));
        new AppSession(_folder).End();

        Assert.Null(Start(FirstStart.AddHours(1)));
    }

    [Fact]
    public void ARunThatNeverEnded_Crashed_AndIsToldOnce()
    {
        Start(FirstStart);

        Assert.Equal(new CrashedSession(FirstStart, 42, "1.0.0", ""), Start(FirstStart.AddHours(1)));
        new AppSession(_folder).End();
        Assert.Null(Start(FirstStart.AddHours(2)));
    }

    [Fact]
    public void APowerCut_IsNoCrash_UnlessAnExceptionWasRecorded()
    {
        Start(FirstStart);
        var afterPowerCut = FirstStart.AddHours(2);
        Assert.Null(Start(afterPowerCut.AddMinutes(5), windowsStarted: afterPowerCut));

        new AppSession(_folder).RecordCrash(Thrown());
        Assert.NotNull(Start(afterPowerCut.AddHours(3), windowsStarted: afterPowerCut.AddHours(2)));
    }

    [Fact]
    public void TheException_IsTold_WithoutMessagesOrPaths()
    {
        Start(FirstStart);
        new AppSession(_folder).RecordCrash(Thrown());

        var text = Start(FirstStart.AddHours(1))!.ExceptionText;

        Assert.StartsWith("System.InvalidOperationException (0x80131509)", text, StringComparison.Ordinal);
        Assert.Contains($"{nameof(AppSessionTests)}.{nameof(Thrown)}", text);
        Assert.Contains("caused by System.IO.IOException", text);
        Assert.DoesNotContain("secret", text);
        Assert.DoesNotContain(".cs", text);
    }

    [Fact]
    public void ADamagedFile_IsNoCrash()
    {
        File.WriteAllText(Path.Combine(_folder, "session.txt"), "?");

        Assert.Null(Start(FirstStart));
    }
}
