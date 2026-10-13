using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DeadMode.Watchdog;

/// <summary>
/// DeadMode Watchdog — a tiny, independent console process that monitors the main DeadMode app.
///
/// Purpose: If the main process crashes while DeadMode is active, the hooks die automatically
/// (they're per-thread), but the display may remain off and audio may remain muted.
/// This watchdog restores both independently.
///
/// Arguments: mainProcessId recoveryDeadlineUtc stateFilePath
///
/// Behavior:
///   1. Poll every 5 seconds
///   2. If main process has exited OR deadline has passed OR state file is gone:
///      - Turn display ON
///      - Unmute audio
///      - Delete state file
///      - Exit
/// </summary>
internal static class Program
{
    private const uint WM_SYSCOMMAND = 0x0112;
    private const int SC_MONITORPOWER = 0xF170;
    private const int MONITOR_ON = -1;

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern nint SendMessage(nint hWnd, uint Msg, nint wParam, nint lParam);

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
        public nint dwExtraInfo;
    }

    private static int Main(string[] args)
    {
        if (args.Length < 3)
        {
            Console.Error.WriteLine("Usage: DeadMode.Watchdog <mainProcessId> <recoveryDeadlineUtc> <stateFilePath>");
            return 1;
        }

        if (!int.TryParse(args[0], out int mainProcessId))
        {
            Console.Error.WriteLine($"Invalid process ID: {args[0]}");
            return 1;
        }

        if (!DateTime.TryParse(args[1], null, System.Globalization.DateTimeStyles.RoundtripKind, out DateTime deadline))
        {
            Console.Error.WriteLine($"Invalid deadline: {args[1]}");
            return 1;
        }

        string stateFilePath = args[2];

        Console.WriteLine($"Watchdog started. Monitoring PID {mainProcessId}, deadline {deadline:O}");

        while (true)
        {
            Thread.Sleep(5000); // Poll every 5 seconds

            bool shouldRestore = false;
            string reason = "";

            // Check 1: Has the main process exited?
            try
            {
                using var process = Process.GetProcessById(mainProcessId);
                if (process.HasExited)
                {
                    shouldRestore = true;
                    reason = "main process has exited";
                }
            }
            catch (ArgumentException)
            {
                // Process not found — it has exited
                shouldRestore = true;
                reason = "main process not found (exited)";
            }
            catch { }

            // Check 2: Has the deadline passed?
            if (!shouldRestore && DateTime.UtcNow > deadline)
            {
                shouldRestore = true;
                reason = "recovery deadline exceeded";
            }

            // Check 3: Has the state file been removed? (normal restore happened)
            if (!shouldRestore && !File.Exists(stateFilePath))
            {
                Console.WriteLine("State file removed — main app restored normally. Watchdog exiting.");
                return 0;
            }

            if (shouldRestore)
            {
                Console.WriteLine($"Watchdog triggering emergency restore: {reason}");
                EmergencyRestore(stateFilePath);
                return 0;
            }
        }
    }

    /// <summary>
    /// Restores display and audio state, then cleans up the state file.
    /// This is intentionally simple — no complex logic, no hooks, no UI.
    /// </summary>
    private static void EmergencyRestore(string stateFilePath)
    {
        // 1. Turn display ON
        try
        {
            SendMessage((nint)0xFFFF, WM_SYSCOMMAND, (nint)SC_MONITORPOWER, (nint)MONITOR_ON);
            Console.WriteLine("Display restore: sent SC_MONITORPOWER ON");

            // Backup: simulate mouse move to force wake
            SimulateMouseMove();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Display restore failed: {ex.Message}");
        }

        // 2. Unmute audio
        try
        {
            ForceUnmuteAudio();
            Console.WriteLine("Audio restore: unmuted");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Audio restore failed: {ex.Message}");
        }

        // 3. Delete state file
        try
        {
            if (File.Exists(stateFilePath))
                File.Delete(stateFilePath);
            Console.WriteLine("State file deleted");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"State file cleanup failed: {ex.Message}");
        }
    }

    private static void SimulateMouseMove()
    {
        var input = new INPUT
        {
            type = 0, // INPUT_MOUSE
            mi = new MOUSEINPUT { dx = 1, dy = 0, dwFlags = 0x0001 } // MOUSEEVENTF_MOVE
        };
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
        input.mi.dx = -1;
        SendInput(1, [input], Marshal.SizeOf<INPUT>());
    }

    // ==================== COM interop for audio ====================

    private static void ForceUnmuteAudio()
    {
        object? enumeratorObj = null;
        object? deviceObj = null;
        object? volumeObj = null;
        try
        {
            var enumeratorType = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
            if (enumeratorType == null) return;
            enumeratorObj = Activator.CreateInstance(enumeratorType);
            if (enumeratorObj == null) return;

            var enumerator = (IMMDeviceEnumerator)enumeratorObj;
            enumerator.GetDefaultAudioEndpoint(0, 1, out deviceObj);
            if (deviceObj == null) return;

            var device = (IMMDevice)deviceObj;
            Guid iid = new("5CDF2C82-841E-4546-9722-0CF74078229A");
            device.Activate(ref iid, 0, nint.Zero, out volumeObj);
            if (volumeObj == null) return;

            var volume = (IAudioEndpointVolume)volumeObj;
            Guid ctx = Guid.Empty;
            volume.SetMute(false, ref ctx);
        }
        finally
        {
            if (volumeObj != null) Marshal.ReleaseComObject(volumeObj);
            if (deviceObj != null) Marshal.ReleaseComObject(deviceObj);
            if (enumeratorObj != null) Marshal.ReleaseComObject(enumeratorObj);
        }
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int dwStateMask, out nint ppDevices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, [MarshalAs(UnmanagedType.IUnknown)] out object ppDevice);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(ref Guid iid, int dwClsCtx, nint pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(nint pNotify);
        int UnregisterControlChangeNotify(nint pNotify);
        int GetChannelCount(out uint pnChannelCount);
        int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        int GetMasterVolumeLevel(out float pfLevelDB);
        int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        int GetMasterVolumeLevelScalar(out float pfLevel);
        int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
        int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
        int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }
}
