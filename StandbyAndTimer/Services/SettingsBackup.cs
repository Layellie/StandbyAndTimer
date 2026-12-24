using System.IO;
using System.Text.Json;
using StandbyAndTimer.Core.Models;

namespace StandbyAndTimer.Services;

/// <summary>
/// A copy of the settings, written before an in-app update starts its
/// installer, in the format of Export settings (Import settings reads it).
/// One file per version, next to the log; the last three are kept.
/// </summary>
internal static class SettingsBackup
{
    private const int    Kept        = 3;
    private const string FilePattern = "settings-v*.json";

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    internal static string Folder => Path.Combine(Logger.DataDirectory, "backups");

    /// <summary>The written file, or null: a backup that fails is logged and does not stop the update.</summary>
    internal static string? Write(AppSettings settings, string version, string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, $"settings-v{version.Split('+')[0]}.json");
            // A new file under a random name, then moved into place: a half-written
            // file never replaces a good one, and a planted link is not followed.
            string temp = Path.Combine(folder, Path.GetRandomFileName());
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew))
                    JsonSerializer.Serialize(stream, settings, Options);
                File.Move(temp, file, overwrite: true);
            }
            catch
            {
                File.Delete(temp);
                throw;
            }
            Logger.Info($"Settings backed up to {file}");

            foreach (var old in new DirectoryInfo(folder).GetFiles(FilePattern).OrderByDescending(f => f.LastWriteTimeUtc).Skip(Kept))
                old.Delete();
            return file;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Logger.Warn($"Settings backup failed: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }
}
