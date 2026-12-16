namespace Brightstar.Core.Interop;

/// <summary>Reads the title of the current foreground window for the router prompt.</summary>
public static class ForegroundWindowInfo
{
    public static string? GetForegroundWindowTitle()
    {
        try
        {
            var handle = NativeMethods.GetForegroundWindow();
            if (handle == IntPtr.Zero)
            {
                return null;
            }

            var length = NativeMethods.GetWindowTextLengthW(handle);
            if (length <= 0)
            {
                return null;
            }

            var buffer = new char[Math.Min(length + 1, 512)];
            var copied = NativeMethods.GetWindowTextW(handle, buffer, buffer.Length);
            if (copied <= 0)
            {
                return null;
            }

            var title = new string(buffer, 0, copied).Trim();
            return title.Length == 0 ? null : title;
        }
        catch
        {
            return null;
        }
    }
}
