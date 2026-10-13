using System.Runtime.InteropServices;

namespace DeadMode.Services;

/// <summary>
/// Controls the display power state using the standard Windows SC_MONITORPOWER API.
/// This does NOT modify drivers, firmware, registry, EDID, or Device Manager state.
/// The display physically powers down via DPMS while the GPU remains fully active.
/// </summary>
public sealed class DisplayService : IDisposable
{
    private const int WM_SYSCOMMAND = 0x0112;
    private const int SC_MONITORPOWER = 0xF170;
    private const int MONITOR_OFF = 2;
    private const int MONITOR_ON = -1;
    private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);

    private System.Threading.Timer? _keepOffTimer;
    private volatile bool _isOff;

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    /// <summary>
    /// Turns the display off and starts a periodic timer to keep it off.
    /// Any accidental input leak that wakes the monitor will be counteracted.
    /// </summary>
    public void TurnOff(int keepOffIntervalMs)
    {
        _isOff = true;

        // Send the initial off command
        SendMonitorPower(MONITOR_OFF);

        // Start a periodic timer to re-send the off command
        _keepOffTimer?.Dispose();
        _keepOffTimer = new System.Threading.Timer(
            _ =>
            {
                if (_isOff)
                {
                    try { SendMonitorPower(MONITOR_OFF); }
                    catch { /* non-critical — display may briefly wake, that's safe */ }
                }
            },
            null,
            keepOffIntervalMs,
            keepOffIntervalMs);
    }

    /// <summary>
    /// Turns the display back on. Safe to call multiple times (idempotent).
    /// </summary>
    public void TurnOn()
    {
        _isOff = false;
        _keepOffTimer?.Dispose();
        _keepOffTimer = null;

        // Send the on command. Also simulate a mouse move to ensure the display wakes.
        SendMonitorPower(MONITOR_ON);

        // Backup: simulate a tiny mouse movement to force wake on stubborn hardware
        try { SimulateMouseMove(); }
        catch { /* non-critical fallback */ }
    }

    public void Dispose()
    {
        _isOff = false;
        _keepOffTimer?.Dispose();
        _keepOffTimer = null;
    }

    private static void SendMonitorPower(int state)
    {
        SendMessage(HWND_BROADCAST, WM_SYSCOMMAND, (IntPtr)SC_MONITORPOWER, (IntPtr)state);
    }

    // --- Mouse simulation as a fallback wake mechanism ---

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    private const uint INPUT_MOUSE = 0;
    private const uint MOUSEEVENTF_MOVE = 0x0001;

    private static void SimulateMouseMove()
    {
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            mi = new MOUSEINPUT { dx = 1, dy = 0, dwFlags = MOUSEEVENTF_MOVE }
        };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());

        // Move back
        input.mi.dx = -1;
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }
}
