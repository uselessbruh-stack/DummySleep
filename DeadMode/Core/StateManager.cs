using System.IO;
using System.Text.Json;

namespace DeadMode.Core;

/// <summary>
/// Manages persistent state on disk so that:
/// 1. The watchdog can read the recovery deadline.
/// 2. If the app crashes or Windows reboots, startup recovery can detect stale state.
///
/// State is written atomically (write temp → rename) to prevent corruption.
/// Stored in %LOCALAPPDATA%\DeadMode\state.json.
/// </summary>
public static class StateManager
{
    /// <summary>
    /// Represents the persisted DeadMode state.
    /// </summary>
    public sealed class DeadModeState
    {
        public bool IsActive { get; set; }
        public DateTime ActivatedAtUtc { get; set; }
        public DateTime RecoveryDeadlineUtc { get; set; }
        public bool WasMutedBefore { get; set; }
        public int MainProcessId { get; set; }
    }

    /// <summary>
    /// Atomically writes the state file. Creates the directory if needed.
    /// </summary>
    public static void Save(DeadModeState state, string filePath)
    {
        string dir = Path.GetDirectoryName(filePath)!;
        Directory.CreateDirectory(dir);

        string tempPath = filePath + ".tmp";
        string json = JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(tempPath, json);

        // Atomic rename (overwrite if exists)
        File.Move(tempPath, filePath, overwrite: true);
    }

    /// <summary>
    /// Reads the state file. Returns null if the file doesn't exist or is corrupt.
    /// </summary>
    public static DeadModeState? Load(string filePath)
    {
        try
        {
            if (!File.Exists(filePath))
                return null;

            string json = File.ReadAllText(filePath);
            return JsonSerializer.Deserialize<DeadModeState>(json);
        }
        catch
        {
            // Corrupt state file — treat as no state (safe default)
            return null;
        }
    }

    /// <summary>
    /// Deletes the state file. Safe to call if it doesn't exist.
    /// </summary>
    public static void Delete(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
                File.Delete(filePath);
        }
        catch
        {
            // Non-critical — worst case the file is cleaned up on next startup
        }
    }
}
