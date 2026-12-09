namespace FoldBridge.Windows;

internal static class AdbLocator
{
    public static IEnumerable<string> Candidates(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            yield return explicitPath;
            yield break;
        }

        var configuredPath = Environment.GetEnvironmentVariable("ADB_PATH");
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            yield return configuredPath;
        }

        foreach (var sdkVariable in new[] { "ANDROID_SDK_ROOT", "ANDROID_HOME" })
        {
            var sdkRoot = Environment.GetEnvironmentVariable(sdkVariable);
            if (!string.IsNullOrWhiteSpace(sdkRoot))
            {
                yield return Path.Combine(sdkRoot, "platform-tools", "adb.exe");
            }
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            yield return Path.Combine(localAppData, "Android", "Sdk", "platform-tools", "adb.exe");
        }

        yield return "adb.exe";
        yield return "adb";
    }
}
