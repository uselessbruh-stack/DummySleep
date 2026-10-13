using System.Runtime.InteropServices;

namespace DeadMode.Services;

/// <summary>
/// Controls system audio mute state using the Windows Core Audio API (COM interop).
/// Does NOT disable the audio driver or modify any system settings.
/// Preserves and restores the previous mute state on recovery.
/// </summary>
public sealed class AudioService : IDisposable
{
    private bool _previousMuteState;
    private bool _stateCapured;

    /// <summary>
    /// Records the current mute state and then mutes the system audio.
    /// </summary>
    public void MuteAndSaveState()
    {
        IAudioEndpointVolume? volume = null;
        try
        {
            volume = GetDefaultEndpointVolume();
            if (volume == null) return;

            volume.GetMute(out _previousMuteState);
            _stateCapured = true;

            if (!_previousMuteState)
            {
                var guid = Guid.Empty;
                volume.SetMute(true, ref guid);
            }
        }
        finally
        {
            if (volume != null) Marshal.ReleaseComObject(volume);
        }
    }

    /// <summary>
    /// Restores the mute state that was saved before activation.
    /// If the system was already muted before DeadMode, it stays muted.
    /// Safe to call multiple times (idempotent).
    /// </summary>
    public void RestoreState()
    {
        IAudioEndpointVolume? volume = null;
        try
        {
            volume = GetDefaultEndpointVolume();
            if (volume == null) return;

            if (_stateCapured)
            {
                var guid = Guid.Empty;
                volume.SetMute(_previousMuteState, ref guid);
            }
            else
            {
                // If we never captured state (crash recovery path), unmute to be safe
                var guid = Guid.Empty;
                volume.SetMute(false, ref guid);
            }
        }
        finally
        {
            _stateCapured = false;
            if (volume != null) Marshal.ReleaseComObject(volume);
        }
    }

    /// <summary>
    /// Forcefully unmutes audio. Used by the watchdog for crash recovery
    /// where we don't know the prior state.
    /// </summary>
    public static void ForceUnmute()
    {
        IAudioEndpointVolume? volume = null;
        try
        {
            volume = GetDefaultEndpointVolume();
            if (volume == null) return;
            var guid = Guid.Empty;
            volume.SetMute(false, ref guid);
        }
        finally
        {
            if (volume != null) Marshal.ReleaseComObject(volume);
        }
    }

    public void Dispose()
    {
        // Nothing to dispose — COM objects are released immediately after each call.
    }

    // --- COM interop for Windows Core Audio ---

    private static IAudioEndpointVolume? GetDefaultEndpointVolume()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            int hr = enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out device);
            if (hr != 0 || device == null) return null;

            Guid iid = typeof(IAudioEndpointVolume).GUID;
            hr = device.Activate(ref iid, 0, IntPtr.Zero, out object activated);
            if (hr != 0) return null;

            return activated as IAudioEndpointVolume;
        }
        finally
        {
            if (device != null) Marshal.ReleaseComObject(device);
            if (enumerator != null) Marshal.ReleaseComObject(enumerator);
        }
    }

    // --- COM class and interface definitions (minimal set) ---

    private enum EDataFlow { eRender = 0 }
    private enum ERole { eMultimedia = 1 }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject { }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        // IMMDeviceEnumerator::EnumAudioEndpoints (slot 0) — not used, must be present for vtable
        int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);

        // IMMDeviceEnumerator::GetDefaultAudioEndpoint (slot 1)
        int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice ppDevice);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        // IMMDevice::Activate (slot 0)
        int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        // Slots 0-1: notification registration (not used)
        int RegisterControlChangeNotify(IntPtr pNotify);
        int UnregisterControlChangeNotify(IntPtr pNotify);

        // Slot 2
        int GetChannelCount(out uint pnChannelCount);

        // Slots 3-4: master volume level (dB)
        int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        int GetMasterVolumeLevel(out float pfLevelDB);

        // Slots 5-6: master volume level (scalar 0.0-1.0)
        int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        int GetMasterVolumeLevelScalar(out float pfLevel);

        // Slots 7-10: channel volume (not used but must be present)
        int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
        int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
        int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);

        // Slots 11-12: mute control — the ones we actually use
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }
}
