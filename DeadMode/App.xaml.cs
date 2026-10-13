using System.Windows;
using Application = System.Windows.Application;
using DeadMode.Configuration;
using DeadMode.Core;
using DeadMode.Services;

namespace DeadMode;

/// <summary>
/// Application entry point. Handles:
/// - Startup recovery (stale state file detection)
/// - Global unhandled exception handling
/// - Session ending / shutdown handlers
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Wire up global exception handlers for crash safety
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Logger.Error($"Unhandled domain exception: {args.ExceptionObject}");
            EmergencyRestore();
        };

        DispatcherUnhandledException += (_, args) =>
        {
            Logger.Error("Unhandled dispatcher exception", args.Exception);
            EmergencyRestore();
            args.Handled = true;
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Logger.Error("Unobserved task exception", args.Exception);
            args.SetObserved();
        };

        // Handle Windows session ending (logoff, shutdown)
        SessionEnding += (_, args) =>
        {
            Logger.Info($"Session ending: {args.ReasonSessionEnding}");
            EmergencyRestore();
        };

        // Startup recovery: check for stale DeadMode state
        PerformStartupRecovery();
    }

    /// <summary>
    /// Checks for a stale state marker from a previous crash/reboot and restores normal state.
    /// </summary>
    private static void PerformStartupRecovery()
    {
        try
        {
            var state = StateManager.Load(AppSettings.StateFilePath);
            if (state is { IsActive: true })
            {
                Logger.Info("Stale DeadMode state detected on startup — performing emergency restore");

                // Restore display
                try
                {
                    using var display = new DisplayService();
                    display.TurnOn();
                }
                catch (Exception ex) { Logger.Error("Startup recovery: display restore failed", ex); }

                // Restore audio
                try
                {
                    AudioService.ForceUnmute();
                }
                catch (Exception ex) { Logger.Error("Startup recovery: audio restore failed", ex); }

                // Clean up state file
                StateManager.Delete(AppSettings.StateFilePath);
                Logger.Info("Startup recovery complete");
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Startup recovery check failed", ex);
            // Delete the state file anyway to prevent infinite recovery loops
            StateManager.Delete(AppSettings.StateFilePath);
        }
    }

    /// <summary>
    /// Emergency restore called from exception handlers.
    /// Uses direct P/Invoke calls rather than relying on the controller (which may be broken).
    /// </summary>
    private static void EmergencyRestore()
    {
        try
        {
            using var display = new DisplayService();
            display.TurnOn();
        }
        catch { }

        try { AudioService.ForceUnmute(); } catch { }
        try { StateManager.Delete(AppSettings.StateFilePath); } catch { }
    }
}
