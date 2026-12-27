namespace WPods.Core;

/// <summary>Stands in for the app's file log, so the checks write nothing to disk.</summary>
internal static class Log
{
    public static void Info(string area, string message) => _ = (area, message);

    public static void Warn(string area, string message) => _ = (area, message);
}
