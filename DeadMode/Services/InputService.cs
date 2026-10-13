using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DeadMode.Services;

/// <summary>
/// Installs low-level keyboard and mouse hooks to block normal input while DeadMode is active.
/// Recovery hotkey combinations are detected INSIDE the hook callback (before the block decision)
/// so they cannot be accidentally filtered out.
///
/// Does NOT disable devices, drivers, HID, USB, or touchpad.
/// Hooks are automatically removed by Windows when the process exits.
/// </summary>
public sealed class InputService : IDisposable
{
    // --- Hook type constants ---
    private const int WH_KEYBOARD_LL = 13;
    private const int WH_MOUSE_LL = 14;

    // --- Keyboard message constants ---
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;

    // --- Virtual key codes ---
    private const int VK_CONTROL = 0x11;
    private const int VK_SHIFT = 0x10;
    private const int VK_MENU = 0x12;    // Alt key
    private const int VK_LCONTROL = 0xA2;
    private const int VK_RCONTROL = 0xA3;
    private const int VK_LSHIFT = 0xA0;
    private const int VK_RSHIFT = 0xA1;
    private const int VK_LMENU = 0xA4;
    private const int VK_RMENU = 0xA5;
    private const int VK_R = 0x52;
    private const int VK_D = 0x44;
    private const int VK_F12 = 0x7B;

    // --- P/Invoke ---
    private delegate IntPtr LowLevelProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    // --- Fields ---

    // CRITICAL: These delegates must be stored as fields to prevent GC collection.
    // If the delegate is collected, Windows will call a dangling pointer → crash.
    private readonly LowLevelProc _keyboardProc;
    private readonly LowLevelProc _mouseProc;

    private IntPtr _keyboardHookId = IntPtr.Zero;
    private IntPtr _mouseHookId = IntPtr.Zero;

    /// <summary>
    /// Fired when any recovery hotkey is detected.
    /// The handler should call DeadModeController.Restore().
    /// </summary>
    public event Action? RecoveryRequested;

    public InputService()
    {
        _keyboardProc = KeyboardHookCallback;
        _mouseProc = MouseHookCallback;
    }

    /// <summary>
    /// Installs both keyboard and mouse low-level hooks.
    /// Returns true if both hooks were installed successfully.
    /// </summary>
    public bool InstallHooks()
    {
        var moduleHandle = GetModuleHandle(null);

        _keyboardHookId = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, moduleHandle, 0);
        if (_keyboardHookId == IntPtr.Zero)
            return false;

        _mouseHookId = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, moduleHandle, 0);
        if (_mouseHookId == IntPtr.Zero)
        {
            // Keyboard hook succeeded but mouse hook failed — clean up keyboard hook
            UnhookWindowsHookEx(_keyboardHookId);
            _keyboardHookId = IntPtr.Zero;
            return false;
        }

        return true;
    }

    /// <summary>
    /// Removes both hooks. Safe to call multiple times (idempotent).
    /// </summary>
    public void RemoveHooks()
    {
        if (_keyboardHookId != IntPtr.Zero)
        {
            try { UnhookWindowsHookEx(_keyboardHookId); } catch { /* non-critical */ }
            _keyboardHookId = IntPtr.Zero;
        }

        if (_mouseHookId != IntPtr.Zero)
        {
            try { UnhookWindowsHookEx(_mouseHookId); } catch { /* non-critical */ }
            _mouseHookId = IntPtr.Zero;
        }
    }

    public bool IsHooked => _keyboardHookId != IntPtr.Zero || _mouseHookId != IntPtr.Zero;

    public void Dispose()
    {
        RemoveHooks();
    }

    // --- Hook callbacks ---

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = (int)wParam;
            bool isKeyDown = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;

            if (isKeyDown)
            {
                var hookStruct = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                int vk = (int)hookStruct.vkCode;

                // Check recovery combos BEFORE blocking.
                // Use GetAsyncKeyState for modifier detection — this is more reliable
                // than tracking state manually, especially across focus changes.
                if (IsCtrlAltShiftHeld())
                {
                    if (vk == VK_R || vk == VK_F12)
                    {
                        // Recovery hotkey detected! Allow through and fire event.
                        RecoveryRequested?.Invoke();
                        return CallNextHookEx(_keyboardHookId, nCode, wParam, lParam);
                    }
                }
            }

            // Block all other input by returning 1
            return (IntPtr)1;
        }

        return CallNextHookEx(_keyboardHookId, nCode, wParam, lParam);
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            // Block all mouse input — return 1
            return (IntPtr)1;
        }

        return CallNextHookEx(_mouseHookId, nCode, wParam, lParam);
    }

    /// <summary>
    /// Checks if Ctrl+Alt+Shift are all currently held down using GetAsyncKeyState.
    /// This is checked inside the hook callback to detect recovery combos.
    /// </summary>
    private static bool IsCtrlAltShiftHeld()
    {
        bool ctrl = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
        bool alt = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
        bool shift = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
        return ctrl && alt && shift;
    }
}
