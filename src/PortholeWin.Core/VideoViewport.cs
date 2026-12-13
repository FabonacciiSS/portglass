namespace PortholeWin.Core;

/// <summary>
/// Maps points from a letterboxed ("uniform") video view back to device pixels.
/// </summary>
/// <remarks>
/// The video is drawn with <c>Stretch="Uniform"</c>, so a 652x1440 stream inside a 400x800
/// control is scaled by <c>min(400/652, 800/1440)</c> and centred, leaving bars on two sides.
/// Touch injection needs coordinates in device pixels, so both the scale and the bar offsets
/// have to be undone — and clicks that land on a bar must be ignored, not clamped.
/// </remarks>
public readonly record struct VideoViewport(
    double Scale,
    double OffsetX,
    double OffsetY,
    int VideoWidth,
    int VideoHeight)
{
    public static VideoViewport Create(double viewWidth, double viewHeight, int videoWidth, int videoHeight)
    {
        if (viewWidth <= 0 || viewHeight <= 0 || videoWidth <= 0 || videoHeight <= 0)
        {
            return new VideoViewport(0, 0, 0, Math.Max(0, videoWidth), Math.Max(0, videoHeight));
        }

        double scale = Math.Min(viewWidth / videoWidth, viewHeight / videoHeight);
        double displayedWidth = videoWidth * scale;
        double displayedHeight = videoHeight * scale;

        return new VideoViewport(
            scale,
            (viewWidth - displayedWidth) / 2,
            (viewHeight - displayedHeight) / 2,
            videoWidth,
            videoHeight);
    }

    public bool IsValid => Scale > 0 && VideoWidth > 0 && VideoHeight > 0;

    /// <summary>Converts a view point to device pixels; false when outside the video area.</summary>
    public bool TryMap(double x, double y, out int deviceX, out int deviceY)
    {
        deviceX = 0;
        deviceY = 0;

        if (!IsValid)
        {
            return false;
        }

        double vx = (x - OffsetX) / Scale;
        double vy = (y - OffsetY) / Scale;

        if (vx < 0 || vy < 0 || vx >= VideoWidth || vy >= VideoHeight)
        {
            return false;
        }

        deviceX = (int)vx;
        deviceY = (int)vy;
        return true;
    }
}
