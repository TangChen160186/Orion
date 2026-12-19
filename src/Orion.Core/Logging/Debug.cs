using System.Collections.Concurrent;
using System.Text;

namespace Orion;

public enum LogType { Info = 0, Warning = 1, Error = 2 }

public readonly struct LogEntry
{
    public readonly LogType Type;
    public readonly string Message;
    public readonly string Time;
    public readonly string Stack;
    public LogEntry(LogType type, string message, string stack = null)
    {
        Type = type; Message = message; Stack = stack; Time = DateTime.Now.ToString("HH:mm:ss.fff");
    }
}

/// <summary>Unity-style Debug logging facade with a console sink for the editor.</summary>
public static class Debug
{
    static readonly List<LogEntry> s_Entries = new();
    static readonly object s_Lock = new();
    public static event Action<LogEntry> Logged;
    public static bool EchoToConsole = true;
    public static int InfoCount { get; private set; }
    public static int WarningCount { get; private set; }
    public static int ErrorCount { get; private set; }

    public static IReadOnlyList<LogEntry> Entries { get { lock (s_Lock) return s_Entries.ToArray(); } }

    static void Add(LogType type, string msg, string stack = null)
    {
        var e = new LogEntry(type, msg, stack);
        lock (s_Lock)
        {
            s_Entries.Add(e);
            if (s_Entries.Count > 2000) s_Entries.RemoveAt(0);
            if (type == LogType.Info) InfoCount++; else if (type == LogType.Warning) WarningCount++; else ErrorCount++;
        }
        if (EchoToConsole)
        {
            var old = Console.ForegroundColor;
            Console.ForegroundColor = type == LogType.Error ? ConsoleColor.Red : type == LogType.Warning ? ConsoleColor.Yellow : ConsoleColor.Gray;
            Console.WriteLine($"[{e.Time}] [{type}] {msg}");
            Console.ForegroundColor = old;
        }
        Logged?.Invoke(e);
    }

    public static void Log(object message) => Add(LogType.Info, message?.ToString() ?? "null");
    public static void LogFormat(string fmt, params object[] args) => Add(LogType.Info, string.Format(fmt, args));
    public static void LogWarning(object message) => Add(LogType.Warning, message?.ToString() ?? "null");
    public static void LogError(object message) => Add(LogType.Error, message?.ToString() ?? "null");
    public static void LogException(Exception ex) => Add(LogType.Error, ex.Message, ex.StackTrace);
    public static void Clear()
    {
        lock (s_Lock) s_Entries.Clear();
        InfoCount = WarningCount = ErrorCount = 0;
    }
}
