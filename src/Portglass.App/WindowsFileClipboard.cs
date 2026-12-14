using System.Runtime.InteropServices;
using System.Text;

namespace Portglass.App;

/// <summary>
/// Puts a real file on the Windows clipboard (<c>CF_HDROP</c>), so after pulling something off
/// the phone the user can press Ctrl+V in Explorer, a chat window, or anywhere else that accepts
/// a pasted file. Avalonia's clipboard API only carries text.
/// </summary>
internal static class WindowsFileClipboard
{
    private const uint CfHDrop = 15;
    private const uint GmemMoveable = 0x0002;

    public static bool SetFile(string path)
    {
        byte[] pathBytes = Encoding.Unicode.GetBytes(path + "\0");

        // DROPFILES header (20 bytes) + UTF-16 path + terminating NUL, in one moveable block.
        int size = 20 + pathBytes.Length + 2;
        IntPtr block = GlobalAlloc(GmemMoveable, (UIntPtr)size);
        if (block == IntPtr.Zero)
        {
            return false;
        }

        IntPtr target = GlobalLock(block);
        if (target == IntPtr.Zero)
        {
            GlobalFree(block);
            return false;
        }

        try
        {
            var buffer = new byte[size];
            BitConverter.GetBytes(20).CopyTo(buffer, 0);      // pFiles: offset of the file list
            BitConverter.GetBytes(0).CopyTo(buffer, 4);       // pt.x
            BitConverter.GetBytes(0).CopyTo(buffer, 8);       // pt.y
            BitConverter.GetBytes(0).CopyTo(buffer, 12);      // fNC
            BitConverter.GetBytes(1).CopyTo(buffer, 16);      // fWide: UTF-16 list
            pathBytes.CopyTo(buffer, 20);
            Marshal.Copy(buffer, 0, target, size);
        }
        finally
        {
            GlobalUnlock(block);
        }

        if (!OpenClipboard(IntPtr.Zero))
        {
            GlobalFree(block);
            return false;
        }

        try
        {
            EmptyClipboard();

            // On success the clipboard owns the block; do not free it.
            if (SetClipboardData(CfHDrop, block) != IntPtr.Zero)
            {
                return true;
            }

            GlobalFree(block);
            return false;
        }
        finally
        {
            CloseClipboard();
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr owner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint format, IntPtr memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr memory);
}
