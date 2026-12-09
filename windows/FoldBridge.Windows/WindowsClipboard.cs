using System.Runtime.InteropServices;
using System.Text;

namespace FoldBridge.Windows;

internal static class WindowsClipboard
{
    internal const int MaximumTextCharacters = 65_536;

    private const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 0x0002;
    private const uint GmemZeroInit = 0x0040;
    private const int OpenAttempts = 20;
    private const int WriteAttempts = 3;
    private const int RetryDelayMs = 15;

    public static string? ReadText()
    {
        if (!IsClipboardFormatAvailable(CfUnicodeText) || !OpenWithRetry(IntPtr.Zero)) return null;

        try
        {
            var handle = GetClipboardData(CfUnicodeText);
            if (handle == IntPtr.Zero) return null;

            var pointer = GlobalLock(handle);
            if (pointer == IntPtr.Zero) return null;
            try
            {
                var byteCount = GlobalSize(handle).ToUInt64();
                if (byteCount < sizeof(char)) return null;
                var characterCount = (int)Math.Min(
                    (byteCount / sizeof(char)) - 1,
                    MaximumTextCharacters);
                return NormalizeText(Marshal.PtrToStringUni(pointer, characterCount));
            }
            finally
            {
                GlobalUnlock(handle);
            }
        }
        finally
        {
            CloseClipboard();
        }
    }

    public static bool WriteText(string text, IntPtr ownerWindow)
    {
        var normalized = NormalizeText(text);
        if (string.IsNullOrEmpty(normalized) || ownerWindow == IntPtr.Zero) return false;

        for (var attempt = 0; attempt < WriteAttempts; attempt++)
        {
            if (
                TryWriteText(normalized, ownerWindow) &&
                string.Equals(ReadText(), normalized, StringComparison.Ordinal)
            ) return true;
            if (attempt + 1 < WriteAttempts) Thread.Sleep(RetryDelayMs);
        }
        return false;
    }

    private static bool TryWriteText(string normalized, IntPtr ownerWindow)
    {
        var bytes = Encoding.Unicode.GetBytes(normalized + '\0');
        var memory = GlobalAlloc(GmemMoveable | GmemZeroInit, (UIntPtr)bytes.Length);
        if (memory == IntPtr.Zero) return false;

        var transferred = false;
        try
        {
            var pointer = GlobalLock(memory);
            if (pointer == IntPtr.Zero) return false;
            try
            {
                Marshal.Copy(bytes, 0, pointer, bytes.Length);
            }
            finally
            {
                GlobalUnlock(memory);
            }

            // EmptyClipboard assigns ownership to the window passed to OpenClipboard.
            // Passing NULL here makes SetClipboardData fail by Win32 contract.
            if (!OpenWithRetry(ownerWindow)) return false;
            try
            {
                if (!EmptyClipboard()) return false;
                transferred = SetClipboardData(CfUnicodeText, memory) != IntPtr.Zero;
                return transferred;
            }
            finally
            {
                CloseClipboard();
            }
        }
        finally
        {
            if (!transferred) GlobalFree(memory);
        }
    }

    internal static string? NormalizeText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var nullIndex = text.IndexOf('\0');
        var bounded = nullIndex >= 0 ? text[..nullIndex] : text;
        if (bounded.Length > MaximumTextCharacters)
        {
            var end = MaximumTextCharacters;
            if (
                char.IsHighSurrogate(bounded[end - 1]) &&
                char.IsLowSurrogate(bounded[end])
            )
            {
                end--;
            }
            bounded = bounded[..end];
        }
        return bounded.Length == 0 ? null : bounded;
    }

    private static bool OpenWithRetry(IntPtr ownerWindow)
    {
        for (var attempt = 0; attempt < OpenAttempts; attempt++)
        {
            if (OpenClipboard(ownerWindow)) return true;
            Thread.Sleep(RetryDelayMs);
        }
        return false;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr owner);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardData(uint format);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint format, IntPtr memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr memory);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr memory);

    [DllImport("kernel32.dll")]
    private static extern UIntPtr GlobalSize(IntPtr memory);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalFree(IntPtr memory);
}
