namespace FoldBridge.Windows;

internal readonly record struct SuppressedKeyboardInput(
    string? Text,
    string? Command,
    string? AndroidAction,
    string? SystemCommand,
    string? NavigationButton = null);

internal static class KeyboardInputTranslator
{
    public static string? CommandFor(
        uint virtualKey,
        bool controlDown,
        bool altDown,
        bool shiftDown)
    {
        if (controlDown && !altDown)
        {
            return virtualKey switch
            {
                0x41 => "select_all",
                0x43 => "copy",
                0x56 => "paste",
                0x58 => "cut",
                _ => null,
            };
        }

        return virtualKey switch
        {
            0x08 => "backspace",
            0x09 => "tab",
            0x0D => shiftDown ? "newline" : "enter",
            0x1B => "escape",
            0x21 => "page_up",
            0x22 => "page_down",
            0x23 => "end",
            0x24 => "home",
            0x25 => "arrow_left",
            0x26 => "arrow_up",
            0x27 => "arrow_right",
            0x28 => "arrow_down",
            0x2E => "delete",
            _ => null,
        };
    }

    public static string? AndroidActionFor(uint virtualKey, bool controlDown, bool altDown)
    {
        if (!controlDown && !altDown && virtualKey == 0x1B) return "back";
        if (!controlDown || !altDown) return null;

        return virtualKey switch
        {
            0x41 => "app_search",
            0x42 => "back",
            0x48 => "home",
            0x52 => "recents",
            _ => null,
        };
    }

    public static string? DedicatedNavigationButtonFor(
        uint virtualKey,
        bool controlDown,
        bool altDown)
    {
        if (controlDown || altDown) return null;
        return virtualKey switch
        {
            0xA6 => "thumb_back",
            0xA7 => "thumb_forward",
            _ => null,
        };
    }

    public static string? SystemCommandFor(uint virtualKey, bool controlDown, bool altDown) =>
        controlDown && altDown && virtualKey == 0x51 ? "quit" : null;
}
