using System;
using BepInEx.Configuration;

namespace BepInEx.Logging;

/// <summary>
///     Logs entries using a console spawned by BepInEx.
/// </summary>
public class ConsoleLogListener : ILogListener
{
    protected static readonly ConfigEntry<LogLevel> ConfigConsoleDisplayedLevel = ConfigFile.CoreConfig.Bind(
     "Logging.Console", "LogLevels",
     LogLevel.Fatal | LogLevel.Error | LogLevel.Warning | LogLevel.Message | LogLevel.Info,
     "Only displays the specified log levels in the console output.");

    /// <inheritdoc />
    public LogLevel LogLevelFilter => ConfigConsoleDisplayedLevel.Value;

    /// <inheritdoc />
    public void LogEvent(object sender, LogEventArgs eventArgs)
    {
        lock (ConsoleManager.WriteLock)
            Write(eventArgs);
    }

    private static void Write(LogEventArgs eventArgs)
    {
        var stream = ConsoleManager.ConsoleStream;
        if (stream == null)
            return;

        // Coloured like the SPT server's console, the colour is reset before the line break so a background does not spill
        var level = eventArgs.Level.GetHighestLevel();
        ConsoleManager.SetConsoleColor(GetTextColor(level));
        if (level == LogLevel.Fatal)
            ConsoleManager.SetConsoleBackgroundColor(ConsoleColor.Red);

        stream.Write(eventArgs.ToString());

        if (level == LogLevel.Fatal)
            ConsoleManager.SetConsoleBackgroundColor(ConsoleColor.Black);
        ConsoleManager.SetConsoleColor(ConsoleColor.Gray);
        stream.Write(Environment.NewLine);
    }

    /// <summary>
    ///     Get the text colour the SPT server uses for a level, fatal entries also get a red background
    /// </summary>
    /// <param name="level">Highest level of the entry</param>
    /// <returns>Text colour</returns>
    private static ConsoleColor GetTextColor(LogLevel level) =>
        level switch
        {
            LogLevel.Fatal   => ConsoleColor.Black,
            LogLevel.Error   => ConsoleColor.Red,
            LogLevel.Warning => ConsoleColor.Yellow,
            LogLevel.Debug   => ConsoleColor.DarkGray,
            _                => ConsoleColor.Gray
        };

    /// <inheritdoc />
    public void Dispose() { }
}
