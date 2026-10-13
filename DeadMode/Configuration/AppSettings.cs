using System.IO;

namespace DeadMode.Configuration;

/// <summary>
/// Central configuration constants and timeout definitions.
/// All hotkeys and timeout values are defined here for easy modification.
/// </summary>
public static class AppSettings
{
    // --- State file location ---
    public static readonly string AppDataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DeadMode");

    public static readonly string StateFilePath = Path.Combine(AppDataFolder, "state.json");
    public static readonly string LogFilePath = Path.Combine(AppDataFolder, "deadmode.log");
    public static readonly string WatchdogExeName = "DeadMode.Watchdog.exe";

    // --- Timeout options (seconds) ---
    public static readonly (string Label, int Seconds)[] TimeoutOptions =
    [
        ("30 seconds", 30),
        ("1 minute", 60),
        ("2 minutes", 120),
        ("5 minutes", 300),
        ("10 minutes", 600),
        ("15 minutes", 900),
        ("30 minutes", 1800),
        ("60 minutes", 3600),
    ];

    /// <summary>Default timeout index (5 minutes).</summary>
    public const int DefaultTimeoutIndex = 3;

    // --- Display keep-off interval ---
    /// <summary>How often (ms) to re-send the monitor-off command while in DeadMode.</summary>
    public const int DisplayKeepOffIntervalMs = 2000;
}
