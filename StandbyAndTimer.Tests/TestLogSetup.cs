using System.IO;
using System.Runtime.CompilerServices;
using StandbyAndTimer.Services;

namespace StandbyAndTimer.Tests;

// Runs before any test touches Logger: everything the tests log goes to a
// temp folder instead of the user's %APPDATA%\StandbyAndTimer\log.txt.
internal static class TestLogSetup
{
    internal static readonly string Dir = Path.Combine(Path.GetTempPath(), "StandbyAndTimer.Tests-log");

    [ModuleInitializer]
    internal static void Init() => Environment.SetEnvironmentVariable(Logger.LogDirVariable, Dir);

    // Other tests log in parallel: read while they may be appending.
    internal static string ReadLog()
    {
        using var stream = new FileStream(Logger.LogFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

public class TestLogSetupTests
{
    [Fact]
    public void Tests_log_to_a_temp_folder_not_the_users_log()
    {
        Logger.Info("test log redirect check");

        Assert.StartsWith(TestLogSetup.Dir, Logger.LogFilePath, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("test log redirect check", TestLogSetup.ReadLog());
    }
}
