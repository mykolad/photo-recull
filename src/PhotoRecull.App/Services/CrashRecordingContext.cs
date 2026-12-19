namespace PhotoRecull.App.Services;

// WinUI ends the app for an exception after an await in an async void method, such as a
// button's, without raising UnhandledException. So it's recorded here, on its way there.
internal sealed class CrashRecordingContext(SynchronizationContext inner) : SynchronizationContext
{
    public override void Post(SendOrPostCallback callback, object? state) => inner.Post(Recording(callback), state);

    public override void Send(SendOrPostCallback callback, object? state) => inner.Send(Recording(callback), state);

    public override SynchronizationContext CreateCopy() => new CrashRecordingContext(inner.CreateCopy());

    private static SendOrPostCallback Recording(SendOrPostCallback callback) => state =>
    {
        // Work still running when the window closed, such as a scan telling its progress:
        // there's nothing left to show it in, and WinUI would end the app for trying.
        if (CrashNotice.HasEnded)
            return;
        try
        {
            callback(state);
        }
        catch (Exception ex)
        {
            CrashNotice.Record(ex);
            throw;
        }
    };
}
