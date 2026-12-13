using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using PortholeWin.Media;

namespace PortholeWin.App;

public partial class MainWindow : Window
{
    private readonly MirrorController _controller = new();
    private WriteableBitmap? _bitmap;
    private DecodedFrame? _pending;
    private int _renderQueued;
    private int _snapshotTaken;

    public MainWindow()
    {
        InitializeComponent();

        _controller.FrameDecoded += OnFrameDecoded;
        _controller.StatusChanged += OnStatusChanged;
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        try
        {
            await _controller.StartAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    protected override async void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        await _controller.DisposeAsync();
    }

    private void OnStatusChanged(MirrorStatus status)
    {
        Dispatcher.UIThread.Post(() => StatusText.Text = status.Message);
    }

    /// <summary>
    /// Frames arrive far faster than the UI can present them. Keep only the newest one and
    /// let a single queued post drain it — this is what keeps latency flat instead of growing
    /// a backlog.
    /// </summary>
    private void OnFrameDecoded(DecodedFrame frame)
    {
        Volatile.Write(ref _pending, frame);

        if (Interlocked.Exchange(ref _renderQueued, 1) == 0)
        {
            Dispatcher.UIThread.Post(RenderPending);
        }
    }

    private void RenderPending()
    {
        try
        {
            DecodedFrame? frame = Interlocked.Exchange(ref _pending, null);
            if (frame is not null)
            {
                Present(frame);
            }
        }
        finally
        {
            Volatile.Write(ref _renderQueued, 0);

            if (Volatile.Read(ref _pending) is not null &&
                Interlocked.Exchange(ref _renderQueued, 1) == 0)
            {
                Dispatcher.UIThread.Post(RenderPending);
            }
        }
    }

    private void Present(DecodedFrame frame)
    {
        if (_bitmap is null ||
            _bitmap.PixelSize.Width != frame.Width ||
            _bitmap.PixelSize.Height != frame.Height)
        {
            _bitmap = new WriteableBitmap(
                new Avalonia.PixelSize(frame.Width, frame.Height),
                new Avalonia.Vector(96, 96),
                PixelFormat.Bgra8888,
                AlphaFormat.Opaque);

            VideoImage.Source = _bitmap;
            FitWindow(frame.Width, frame.Height);
        }

        using (ILockedFramebuffer buffer = _bitmap.Lock())
        {
            int rowBytes = frame.Width * 4;

            if (buffer.RowBytes == rowBytes)
            {
                Marshal.Copy(frame.Bgra, 0, buffer.Address, frame.Bgra.Length);
            }
            else
            {
                for (int y = 0; y < frame.Height; y++)
                {
                    Marshal.Copy(
                        frame.Bgra,
                        y * rowBytes,
                        IntPtr.Add(buffer.Address, y * buffer.RowBytes),
                        rowBytes);
                }
            }
        }

        VideoImage.InvalidateVisual();
        MaybeSnapshot();
    }

    /// <summary>
    /// Debug hook: set <c>PORTHOLE_SNAPSHOT=&lt;path.png&gt;</c> and the window renders itself to a
    /// PNG a few seconds after the first frame. Rendering the visual tree avoids all the
    /// ambiguity of OS-level screen grabs (DPI, DWM shadows, occlusion).
    /// </summary>
    private void MaybeSnapshot()
    {
        string? path = Environment.GetEnvironmentVariable("PORTHOLE_SNAPSHOT");
        if (string.IsNullOrEmpty(path) || Interlocked.Exchange(ref _snapshotTaken, 1) != 0)
        {
            return;
        }

        DispatcherTimer.RunOnce(() =>
        {
            try
            {
                var size = new Avalonia.PixelSize(
                    Math.Max(1, (int)Bounds.Width),
                    Math.Max(1, (int)Bounds.Height));

                using var target = new RenderTargetBitmap(size, new Avalonia.Vector(96, 96));
                target.Render(this);
                target.Save(path);
            }
            catch (Exception ex)
            {
                StatusText.Text = $"snapshot failed: {ex.Message}";
            }
        }, TimeSpan.FromSeconds(2));
    }

    private void FitWindow(int width, int height)
    {
        double targetHeight = Height;
        double chrome = 34; // status bar
        double scale = (targetHeight - chrome) / height;
        double targetWidth = Math.Round(width * scale);

        if (targetWidth is > 200 and < 1600 && Math.Abs(targetWidth - Width) > 8)
        {
            Width = targetWidth;
        }
    }
}
