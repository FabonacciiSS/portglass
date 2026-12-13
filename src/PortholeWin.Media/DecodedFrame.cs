namespace PortholeWin.Media;

/// <summary>A decoded video frame converted to 32-bit BGRA.</summary>
/// <remarks>
/// BGRA (not RGBA) because that is what both D3D11 (<c>DXGI_FORMAT_B8G8R8A8_UNORM</c>) and
/// Avalonia's <c>WriteableBitmap</c> expect on Windows.
/// </remarks>
public sealed record DecodedFrame(int Width, int Height, byte[] Bgra, long PtsMicroseconds)
{
    public int Stride => Width * 4;
}
