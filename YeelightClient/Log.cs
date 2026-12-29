using System.IO;

namespace YeelightClient;

/// <summary>A small text log for problems. Writing it must never cause one.</summary>
internal static class Log
{
    private const long MaxSize = 512 * 1024;
    private static readonly Lock Gate = new();

    /// <summary>Nothing is written until this is set.</summary>
    public static string? FilePath { get; set; }

    public static bool IsVerbose { get; set; }

    /// <summary>For measurements and the like, written only when asked for.</summary>
    public static void Detail(string message)
    {
        if (IsVerbose)
            Write(message);
    }

    public static void Write(string message)
    {
        if (FilePath is not { } path)
            return;

        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > MaxSize)
                    File.Move(path, path + ".old", overwrite: true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
