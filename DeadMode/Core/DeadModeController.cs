using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using DeadMode.Configuration;
using DeadMode.Services;

namespace DeadMode.Core;

/// <summary>
/// Orchestrates DeadMode activation and restoration with transactional semantics.
///
/// Activation applies changes in sequence. If any step fails, all previously-applied
/// changes are rolled back immediately.
///
/// Restoration attempts ALL recovery operations, never stopping on individual failures.
/// It is fully idempotent — calling Restore() multiple times is safe.
/// </summary>
public sealed class DeadModeController : IDisposable
{
    private readonly DisplayService _display;
    private readonly AudioService _audio;
    private readonly InputService _input;
    private readonly Dispatcher _dispatcher;

    private DispatcherTimer? _timeoutTimer;
    private Process? _watchdogProcess;
    private bool _isActive;

    /// <summary>Fired when DeadMode state changes (for UI binding).</summary>
    public event Action<bool>? StateChanged;

    public bool IsActive => _isActive;

    public DeadModeController(DisplayService display, AudioService audio, InputService input, Dispatcher dispatcher)
    {
        _display = display;
        _audio = audio;
        _input = input;
        _dispatcher = dispatcher;

        // Wire up recovery from input hooks
        _input.RecoveryRequested += OnRecoveryRequested;
    }

    /// <summary>
    /// Activates DeadMode with transactional semantics.
    /// If any step fails after partial application, immediately restores everything.
    /// </summary>
    public void Activate(int timeoutSeconds)
    {
        if (_isActive)
        {
            Logger.Info("Activate called but already active — ignoring");
            return;
        }

        Logger.Info($"Activating DeadMode. Timeout: {timeoutSeconds}s");
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);

        // Step 1: Persist state BEFORE any changes (so watchdog/startup recovery works)
        try
        {
            var state = new StateManager.DeadModeState
            {
                IsActive = true,
                ActivatedAtUtc = DateTime.UtcNow,
                RecoveryDeadlineUtc = deadline,
                WasMutedBefore = false, // Updated below after we read the actual state
                MainProcessId = Environment.ProcessId
            };
            StateManager.Save(state, AppSettings.StateFilePath);
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to save state file — aborting activation", ex);
            return;
        }

        // Step 2: Start timeout timer (our strongest failsafe)
        try
        {
            StartTimeoutTimer(timeoutSeconds);
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to start timeout timer — aborting activation", ex);
            StateManager.Delete(AppSettings.StateFilePath);
            return;
        }

        // Step 3: Launch watchdog process
        try
        {
            LaunchWatchdog(deadline);
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to launch watchdog — continuing (non-critical)", ex);
            // Non-critical: we still have timeout timer + hotkeys
        }

        // Step 4: Install input hooks
        bool hooksInstalled = false;
        try
        {
            hooksInstalled = _input.InstallHooks();
            if (hooksInstalled)
                Logger.Info("Input hooks installed");
            else
                Logger.Error("Input hooks failed to install — aborting activation");
        }
        catch (Exception ex)
        {
            Logger.Error("Exception installing input hooks — aborting activation", ex);
        }

        if (!hooksInstalled)
        {
            // Critical failure — can't block input, so "dead mode" illusion is broken.
            // Roll back everything.
            StopTimeoutTimer();
            KillWatchdog();
            StateManager.Delete(AppSettings.StateFilePath);
            return;
        }

        // Step 5: Mute audio
        try
        {
            _audio.MuteAndSaveState();
            Logger.Info("Audio muted");
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to mute audio — continuing (cosmetic)", ex);
            // Non-critical: missing audio mute doesn't break the illusion dangerously
        }

        // Step 6: Turn off display (last step — makes the illusion visible)
        try
        {
            _display.TurnOff(AppSettings.DisplayKeepOffIntervalMs);
            Logger.Info("Display turned off");
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to turn off display — aborting and restoring", ex);
            // Display failure IS critical (the whole point is the screen being off)
            Restore();
            return;
        }

        _isActive = true;
        StateChanged?.Invoke(true);
        Logger.Info($"DeadMode fully active. Deadline: {deadline:HH:mm:ss} UTC");
    }

    /// <summary>
    /// Restores normal operation. Attempts ALL recovery operations even if individual ones fail.
    /// Fully idempotent — safe to call multiple times.
    /// </summary>
    public void Restore()
    {
        Logger.Info("Restoring normal operation...");

        // 1. Remove input hooks
        try { _input.RemoveHooks(); Logger.Info("Input hooks removed"); }
        catch (Exception ex) { Logger.Error("Failed to remove input hooks", ex); }

        // 2. Turn display on
        try { _display.TurnOn(); Logger.Info("Display turned on"); }
        catch (Exception ex) { Logger.Error("Failed to turn display on", ex); }

        // 3. Restore audio
        try { _audio.RestoreState(); Logger.Info("Audio state restored"); }
        catch (Exception ex) { Logger.Error("Failed to restore audio", ex); }

        // 4. Stop timeout timer
        try { StopTimeoutTimer(); }
        catch (Exception ex) { Logger.Error("Failed to stop timeout timer", ex); }

        // 5. Kill watchdog
        try { KillWatchdog(); }
        catch (Exception ex) { Logger.Error("Failed to kill watchdog", ex); }

        // 6. Delete state marker (LAST — only after everything else is restored)
        try { StateManager.Delete(AppSettings.StateFilePath); }
        catch (Exception ex) { Logger.Error("Failed to delete state file", ex); }

        _isActive = false;
        StateChanged?.Invoke(false);
        Logger.Info("Restore complete");
    }

    public void Dispose()
    {
        if (_isActive)
            Restore();

        _input.RecoveryRequested -= OnRecoveryRequested;
        _display.Dispose();
        _audio.Dispose();
        _input.Dispose();
    }

    // --- Private helpers ---

    private void OnRecoveryRequested()
    {
        // Recovery hotkey detected in the input hook — restore on the UI thread
        _dispatcher.BeginInvoke(Restore);
    }

    private void StartTimeoutTimer(int timeoutSeconds)
    {
        _timeoutTimer?.Stop();
        _timeoutTimer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(timeoutSeconds)
        };
        _timeoutTimer.Tick += (_, _) =>
        {
            Logger.Info("Timeout reached — auto-restoring");
            _timeoutTimer?.Stop();
            Restore();
        };
        _timeoutTimer.Start();
    }

    private void StopTimeoutTimer()
    {
        _timeoutTimer?.Stop();
        _timeoutTimer = null;
    }

    private void LaunchWatchdog(DateTime deadlineUtc)
    {
        // Find watchdog executable next to the main executable
        string exeDir = AppDomain.CurrentDomain.BaseDirectory;
        string watchdogPath = Path.Combine(exeDir, AppSettings.WatchdogExeName);

        if (!File.Exists(watchdogPath))
        {
            Logger.Error($"Watchdog not found at: {watchdogPath}");
            return;
        }

        string args = $"{Environment.ProcessId} \"{deadlineUtc:O}\" \"{AppSettings.StateFilePath}\"";

        var startInfo = new ProcessStartInfo
        {
            FileName = watchdogPath,
            Arguments = args,
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden
        };

        _watchdogProcess = Process.Start(startInfo);
        if (_watchdogProcess != null)
            Logger.Info($"Watchdog launched: PID {_watchdogProcess.Id}");
        else
            Logger.Error("Watchdog process failed to start");
    }

    private void KillWatchdog()
    {
        if (_watchdogProcess != null)
        {
            try
            {
                if (!_watchdogProcess.HasExited)
                    _watchdogProcess.Kill();
            }
            catch { /* process may have already exited */ }
            finally
            {
                _watchdogProcess.Dispose();
                _watchdogProcess = null;
            }
        }
    }
}
