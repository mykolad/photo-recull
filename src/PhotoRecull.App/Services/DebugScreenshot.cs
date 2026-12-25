#if DEBUG
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace PhotoRecull.App.Services;

// Lets a developer (or an agent) check a screen without clicking through the app:
// the app opens the requested screen, saves its window as it is drawn to a
// PNG and exits. Debug builds only.
internal static partial class DebugScreenshot
{
    public static void CaptureIfRequested(Window window, FrameworkElement root)
    {
        var outputPath = Environment.GetEnvironmentVariable("PHOTORECULL_CAPTURE_PNG");
        if (string.IsNullOrEmpty(outputPath))
            return;

        var handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        ResizeIfRequested(window, handle);
        root.Loaded += async (_, _) =>
        {
            var delaySeconds = int.TryParse(Environment.GetEnvironmentVariable("PHOTORECULL_CAPTURE_DELAY_SECONDS"), out var seconds)
                ? seconds
                : 3;
            await Task.Delay(TimeSpan.FromSeconds(delaySeconds));
            await GrowToContentHeightAsync(window, handle, root);
            HideFocusRectangle(root);
            await Task.Delay(TimeSpan.FromSeconds(0.5));
            if (Environment.GetEnvironmentVariable("PHOTORECULL_CAPTURE_XAML") == "1")
                await SaveXamlPngAsync(root, handle, outputPath);
            else
                await SaveWindowPngAsync(handle, outputPath);
            window.Close();
        };
    }

    // PHOTORECULL_DEBUG_THEME=light|dark, whatever the Windows setting.
    public static ApplicationTheme? RequestedTheme() =>
        Enum.TryParse<ApplicationTheme>(Environment.GetEnvironmentVariable("PHOTORECULL_DEBUG_THEME"), ignoreCase: true, out var theme) ? theme : null;

    // PHOTORECULL_DEBUG_OPEN_PAGE=settings|history opens that page instead of Library.
    // PHOTORECULL_DEBUG_OPEN_PAGE=settings | settings:<target index> | history
    public static string? RequestedPage() => Environment.GetEnvironmentVariable("PHOTORECULL_DEBUG_OPEN_PAGE");

    // PHOTORECULL_DEBUG_SETUP=<Takeout folder, or empty>*<backup folder>*<backup folder>... fills
    // Setup in, without its folder dialogs.
    public static void FillSetupIfRequested(ViewModels.SetupViewModel setup)
    {
        if (Environment.GetEnvironmentVariable("PHOTORECULL_DEBUG_SETUP")?.Split('*') is not [var takeoutFolder, .. var folders])
            return;
        if (takeoutFolder.Length > 0)
        {
            setup.IsTakeoutChosen = true;
            _ = setup.UseTakeoutFolderAsync(takeoutFolder);
        }
        foreach (var folder in folders)
            setup.AddFolder(folder);
    }

    // PHOTORECULL_DEBUG_CRASH=<exception | native>:<seconds> ends the app that way after so
    // long, to check what its next start says. Windows opens it again only after a minute.
    public static async void CrashIfRequested()
    {
        if (Environment.GetEnvironmentVariable("PHOTORECULL_DEBUG_CRASH")?.Split(':') is not [var kind, var seconds])
            return;
        await Task.Delay(TimeSpan.FromSeconds(int.Parse(seconds, System.Globalization.CultureInfo.InvariantCulture)));
        if (kind == "native")
            Environment.FailFast(null);
        throw new InvalidOperationException("Requested by PHOTORECULL_DEBUG_CRASH");
    }

    // PHOTORECULL_DEBUG_OPEN_CLEANUP=<step>:<cleanup id> opens that cleanup's flow
    // and drives it to the step (waiting | takeout-read | takeout-problems | scan | review | review-to-remove | review-staying | review-all | review-touch |
    // preview | preview-burst | preview-deciding | preview-stays | preview-kept | done-staged | done-busy | done-deleted | delete-dialog | change-range | purchase | stage | staged | staged-moveback | staged-preview) using its saved pick, without signing in to Google, so each
    // step can be captured.
    public static (string Step, Guid CleanupId)? RequestedCleanupStep()
    {
        var request = Environment.GetEnvironmentVariable("PHOTORECULL_DEBUG_OPEN_CLEANUP")?.Split(':');
        return request is [var step, var id] && Guid.TryParse(id, out var cleanupId) ? (step, cleanupId) : null;
    }

    public static async Task DriveFlowToStepAsync(ViewModels.CleanupFlowViewModel flow, string step)
    {
        switch (step)
        {
            case "waiting":
                flow.IsSavedPickVisible = false;
                flow.IsPicking = true;
                break;
            case "takeout-reading":
                flow.IsSavedPickVisible = false;
                flow.IsChoosingTakeout = true;
                flow.IsReadingTakeout = true;
                flow.TakeoutProgress = new(3, 15, 0.4, 21000);
                break;
            case "takeout-read" or "takeout-problems":
                flow.IsSavedPickVisible = false;
                flow.IsChoosingTakeout = true;
                flow.TakeoutReport = new(new Core.TakeoutRead([.. Enumerable.Repeat(DateTimeOffset.UnixEpoch, 12480)], 12600, 120)
                {
                    PhotosAndVideos = [new("HEIC", 9140), new("JPG", 2310), new("MOV", 870), new("MP4", 240), new("PNG", 40)],
                    JsonFiles = 12650,
                    SkippedTypes = [new("GIF", 12), new("PDF", 2)],
                    OtherProductsFiles = 1500,
                    Problems = step == "takeout-read" ? [] :
                    [
                        new(@"\\nas\home\Takeout\takeout-20261127T100000Z-003.zip", "The specified network name is no longer available.", IsWholeSource: true),
                        .. Enumerable.Range(1, 6).Select(n => new Core.TakeoutProblem(
                            $"takeout-20261127T100000Z-001.zip › Takeout/Google Photos/Photos from 2026/IMG_482{n}.HEIC.json", "It isn't valid JSON.", IsWholeSource: false)),
                    ],
                });
                break;
            case "scan":
                flow.ShowScanStartingForCapture();
                break;
            case "review" or "review-to-remove" or "review-staying" or "review-all" or "review-touch" or "preview" or "preview-burst" or "preview-deciding" or "preview-stays" or "preview-kept" or "done-staged" or "done-busy" or "done-deleted" or "delete-dialog" or "purchase" or "stage" or "change-range":
                await flow.ContinueFromSavedPickCommand.ExecuteAsync(null);
                if (step == "review-staying")
                    flow.Review?.ShowFilter(Core.Library.ReviewFilter.Staying);
                if (step is "review-all" or "preview-stays")
                    flow.Review?.ShowFilter(Core.Library.ReviewFilter.All);
                if (step is "review-to-remove" or "preview" or "preview-burst" or "preview-deciding" or "preview-kept")
                    flow.Review?.ShowFilter(Core.Library.ReviewFilter.ToRemove);
                var tiles = flow.Review?.Days.SelectMany(d => d.Segments).SelectMany(s => s.Tiles).ToList() ?? [];
                // A photo that goes, a burst frame that goes, one that stays, and one kept by hand.
                var previewed = step switch
                {
                    "preview" => tiles.FirstOrDefault(t => t.IsMarkedToRemove && t.BurstFrames == 0),
                    "preview-burst" => tiles.FirstOrDefault(t => t.IsMarkedToRemove && t.BurstKeptFrame is not null),
                    "preview-deciding" => tiles.FirstOrDefault(t => t.IsMarkedToRemove && t.BurstKeptFrame is not null && t.HasDecidingPhoto),
                    "preview-stays" => tiles.FirstOrDefault(t => t.Kind == ViewModels.ReviewTileKind.Match && t.BurstFrames == 0),
                    "preview-kept" => tiles.FirstOrDefault(t => t.CanBeKept && !t.IsKept),
                    _ => null,
                };
                if (step == "preview-kept" && previewed is { IsKept: false })
                    previewed.ToggleKeepCommand.Execute(null);
                previewed?.OpenPreviewCommand.Execute(null);
                if (step == "preview-deciding")
                    flow.Review?.ShowDecidingPhotoCommand.Execute(null);
                // As on a touch screen, with the first photo kept by hand.
                if (step == "review-touch" && flow.Review is { } review)
                {
                    review.Layout.ShowsKeepAlways = true;
                    tiles.FirstOrDefault(t => t.CanBeKept)?.ToggleKeepCommand.Execute(null);
                }
                if (step is "done-staged" or "done-busy")
                    flow.ShowDoneForCapture(Core.Library.CleanupAction.Staged, withBusyFile: step == "done-busy");
                if (step == "done-deleted")
                    flow.ShowDoneForCapture(Core.Library.CleanupAction.Deleted, withBusyFile: false);
                if (step == "stage")
                    await flow.StageAsync(flow.CandidatesPerTarget().ToDictionary(t => t.Target, t => flow.DefaultStageFolderFor(t.Target)!));
                break;
        }
    }

    // PHOTORECULL_CAPTURE_SIZE=<width>x<height> in effective pixels, like the
    // window's own 1280x800 design size.
    private static void ResizeIfRequested(Window window, IntPtr handle)
    {
        var size = Environment.GetEnvironmentVariable("PHOTORECULL_CAPTURE_SIZE")?.Split('x');
        if (size is [var width, var height] && int.TryParse(width, out var w) && int.TryParse(height, out var h))
        {
            var scale = GetDpiForWindow(handle) / 96.0;
            window.AppWindow.Resize(new SizeInt32((int)(w * scale), (int)(h * scale)));
        }
    }

    // PHOTORECULL_CAPTURE_FULL_HEIGHT=1 makes the window as tall as the page's content,
    // so the screenshot shows what is otherwise scrolled out of view. Lists realize
    // more items as the window grows, so it grows until nothing is left to scroll.
    private static async Task GrowToContentHeightAsync(Window window, IntPtr handle, FrameworkElement root)
    {
        if (Environment.GetEnvironmentVariable("PHOTORECULL_CAPTURE_FULL_HEIGHT") != "1")
            return;
        AllowTallerThanScreen(handle);
        window.AppWindow.Move(new PointInt32(window.AppWindow.Position.X, 0));
        var scale = root.XamlRoot.RasterizationScale;
        for (var attempt = 0; attempt < 6; attempt++)
        {
            var hiddenHeight = ScrollViewersIn(root)
                .Where(s => s.ViewportHeight > 200 && IsShown(s))
                .Select(s => s.ScrollableHeight)
                .DefaultIfEmpty(0)
                .Max();
            if (hiddenHeight < 1)
                return;
            var size = window.AppWindow.Size;
            var height = Math.Min(size.Height + (int)Math.Ceiling(hiddenHeight * scale), MaximumCaptureHeight);
            if (height == size.Height)
                return;
            window.AppWindow.Resize(new SizeInt32(size.Width, height));
            await Task.Delay(TimeSpan.FromSeconds(1.5));
        }
    }

    private const int MaximumCaptureHeight = 16000;

    // Windows keeps a window no taller than the screen, which would cut a long page short.
    private static unsafe void AllowTallerThanScreen(IntPtr handle) =>
        SetWindowSubclass(handle, &RaiseMaximumSize, 1, 0);

    [UnmanagedCallersOnly]
    private static IntPtr RaiseMaximumSize(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam, nuint id, nuint data)
    {
        var result = DefSubclassProc(handle, message, wParam, lParam);
        if (message == WmGetMinMaxInfo)
        {
            // MINMAXINFO.ptMaxTrackSize: the largest size the window can be resized to.
            Marshal.WriteInt32(lParam, 32, MaximumCaptureHeight * 2);
            Marshal.WriteInt32(lParam, 36, MaximumCaptureHeight * 2);
        }
        return result;
    }

    private const uint WmGetMinMaxInfo = 0x0024;

    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SetWindowSubclass(IntPtr handle,
        delegate* unmanaged<IntPtr, uint, IntPtr, IntPtr, nuint, nuint, IntPtr> subclassProc, nuint id, nuint data);

    [LibraryImport("comctl32.dll")]
    private static partial IntPtr DefSubclassProc(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);


    // A page the flow has moved past can stay in the window, hidden.
    private static bool IsShown(UIElement element)
    {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is UIElement { Visibility: not Visibility.Visible } or UIElement { Opacity: 0 })
                return false;
        }
        return true;
    }
    private static IEnumerable<ScrollViewer> ScrollViewersIn(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer scrollViewer)
                yield return scrollViewer;
            foreach (var nested in ScrollViewersIn(child))
                yield return nested;
        }
    }

    // A launch without a mouse click leaves keyboard focus on the first control,
    // drawing a focus rectangle a person starting the app wouldn't see.
    private static void HideFocusRectangle(FrameworkElement root)
    {
        if (FocusManager.GetFocusedElement(root.XamlRoot) is Control focused)
            focused.Focus(FocusState.Pointer);
    }

    // PrintWindow asks Windows for the window as it is composed on screen: the title
    // bar buttons and Mica included, text laid out as the person sees it, and parts
    // beyond the screen's edge drawn too.
    private static async Task SaveWindowPngAsync(IntPtr handle, string outputPath)
    {
        GetWindowRect(handle, out var window);
        // The window's rectangle includes the invisible borders used for resizing;
        // the extended frame bounds are what's drawn.
        DwmGetWindowAttribute(handle, DwmwaExtendedFrameBounds, out var visible, Marshal.SizeOf<Rect>());
        int fullWidth = window.Right - window.Left, fullHeight = window.Bottom - window.Top;
        int left = visible.Left - window.Left, top = visible.Top - window.Top;
        int width = visible.Right - visible.Left, height = visible.Bottom - visible.Top;

        var pixels = new byte[width * height * 4];
        var screen = GetDC(IntPtr.Zero);
        var memory = CreateCompatibleDC(screen);
        var info = new BitmapInfoHeader
        {
            Size = Marshal.SizeOf<BitmapInfoHeader>(), Width = fullWidth, Height = -fullHeight, Planes = 1, BitCount = 32,
        };
        var bitmap = IntPtr.Zero;
        var previous = IntPtr.Zero;
        // A failure throws rather than saving an empty PNG: the app then exits without
        // one, so whoever asked for the screenshot sees it's missing.
        try
        {
            if (memory == IntPtr.Zero)
                throw new InvalidOperationException("Couldn't create a drawing context for the screenshot.");
            bitmap = CreateDIBSection(memory, ref info, 0, out var bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero || bits == IntPtr.Zero)
                throw new InvalidOperationException("Couldn't allocate the screenshot's bitmap.");
            previous = SelectObject(memory, bitmap);
            if (previous == IntPtr.Zero)
                throw new InvalidOperationException("Couldn't select the screenshot's bitmap.");
            if (!PrintWindow(handle, memory, PwRenderFullContent))
                throw new InvalidOperationException("Windows couldn't draw the window for the screenshot.");
            for (var row = 0; row < height; row++)
                Marshal.Copy(bits + ((top + row) * fullWidth + left) * 4, pixels, row * width * 4, width * 4);
        }
        finally
        {
            if (previous != IntPtr.Zero)
                SelectObject(memory, previous);
            if (bitmap != IntPtr.Zero)
                DeleteObject(bitmap);
            if (memory != IntPtr.Zero)
                DeleteDC(memory);
            _ = ReleaseDC(IntPtr.Zero, screen);
        }
        for (var alpha = 3; alpha < pixels.Length; alpha += 4)
            pixels[alpha] = 255;
        await SavePngAsync(pixels, width, height, GetDpiForWindow(handle), outputPath);
    }

    // PHOTORECULL_CAPTURE_XAML=1 renders the page's XAML instead: Windows draws no window
    // while the PC is locked, so PrintWindow would save a blank one. The caption buttons
    // and Mica are missing, and what's see-through goes onto the window's base colour.
    // Open popups, such as a dialog and the dimming behind it, are drawn over the page.
    private static async Task SaveXamlPngAsync(FrameworkElement root, IntPtr handle, string outputPath)
    {
        var page = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
        await page.RenderAsync(root);
        var pixels = DataReaderBytes(await page.GetPixelsAsync());
        var scale = root.XamlRoot.RasterizationScale;
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Reverse())
        {
            if (popup.Child is not FrameworkElement child || child.ActualWidth < 1 || child.ActualHeight < 1)
                continue;
            var layer = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
            await layer.RenderAsync(child);
            var at = child.TransformToVisual(root).TransformPoint(default);
            DrawOver(pixels, page.PixelWidth, page.PixelHeight, DataReaderBytes(await layer.GetPixelsAsync()),
                layer.PixelWidth, layer.PixelHeight, (int)(at.X * scale), (int)(at.Y * scale));
        }
        var background = root.ActualTheme == ElementTheme.Dark ? (R: 0x20, G: 0x20, B: 0x20) : (R: 0xF3, G: 0xF3, B: 0xF3);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            // Premultiplied: the colour already carries its alpha.
            int transparency = 255 - pixels[i + 3];
            pixels[i] = (byte)(pixels[i] + background.B * transparency / 255);
            pixels[i + 1] = (byte)(pixels[i + 1] + background.G * transparency / 255);
            pixels[i + 2] = (byte)(pixels[i + 2] + background.R * transparency / 255);
            pixels[i + 3] = 255;
        }
        await SavePngAsync(pixels, page.PixelWidth, page.PixelHeight, GetDpiForWindow(handle), outputPath);
    }

    // Premultiplied "over": the layer's colour plus what shows through it.
    private static void DrawOver(byte[] pixels, int width, int height, byte[] layer, int layerWidth, int layerHeight, int left, int top)
    {
        for (var y = Math.Max(0, top); y < Math.Min(height, top + layerHeight); y++)
            for (var x = Math.Max(0, left); x < Math.Min(width, left + layerWidth); x++)
            {
                int to = (y * width + x) * 4, from = ((y - top) * layerWidth + (x - left)) * 4;
                int showsThrough = 255 - layer[from + 3];
                for (var c = 0; c < 4; c++)
                    pixels[to + c] = (byte)(layer[from + c] + pixels[to + c] * showsThrough / 255);
            }
    }

    private static byte[] DataReaderBytes(IBuffer buffer)
    {
        var bytes = new byte[buffer.Length];
        using var reader = DataReader.FromBuffer(buffer);
        reader.ReadBytes(bytes);
        return bytes;
    }

    private static async Task SavePngAsync(byte[] pixels, int width, int height, uint dpi, string outputPath)
    {
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, dpi, dpi, pixels);
        await encoder.FlushAsync();

        stream.Seek(0);
        await using var file = File.Create(outputPath);
        await stream.AsStreamForRead().CopyToAsync(file);
    }

    private const uint PwRenderFullContent = 2;
    private const int DwmwaExtendedFrameBounds = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Rect value, int size);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetDC(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [LibraryImport("gdi32.dll")]
    private static partial IntPtr CreateCompatibleDC(IntPtr hdc);

    [LibraryImport("gdi32.dll")]
    private static partial IntPtr CreateDIBSection(IntPtr hdc, ref BitmapInfoHeader info, uint usage, out IntPtr bits, IntPtr section, uint offset);

    [LibraryImport("gdi32.dll")]
    private static partial IntPtr SelectObject(IntPtr hdc, IntPtr gdiObject);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(IntPtr gdiObject);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(IntPtr hdc);
}
#endif
