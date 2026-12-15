using System;
using System.Diagnostics;
using Object = UnityEngine.Object;
using Debug = UnityEngine.Debug;

namespace LowPolyWorldbuilder.Core
{
    /// <summary>Severity of a <see cref="WorldLog"/> message.</summary>
    public enum WorldLogLevel
    {
        /// <summary>Detailed diagnostics. Compiled in only when <c>LPW_LOG_VERBOSE</c> is defined.</summary>
        Verbose = 0,
        /// <summary>Normal informational messages.</summary>
        Info = 1,
        /// <summary>Something unexpected that the system recovered from.</summary>
        Warning = 2,
        /// <summary>An operation failed.</summary>
        Error = 3,
    }

    /// <summary>
    /// Leveled logging with a common <c>[LPW]</c> prefix and an optional category, for example <c>[LPW:Bake]</c>.
    /// </summary>
    /// <remarks>
    /// The verbosity is chosen at compile time rather than with a static runtime setting, so the logger holds no
    /// mutable static state (PK-04). Define <c>LPW_LOG_VERBOSE</c> in the Player settings to compile in
    /// <see cref="Verbose(string, string, Object)"/> calls; without it they are removed with their arguments.
    /// Logging allocates strings and must not be used in per-frame code paths.
    /// </remarks>
    public static class WorldLog
    {
        /// <summary>Prefix written in front of every message.</summary>
        public const string Prefix = "[Geoshift]";

        /// <summary>Compile symbol that enables <see cref="Verbose(string, string, Object)"/> messages.</summary>
        public const string VerboseSymbol = "LPW_LOG_VERBOSE";

        /// <summary>Logs a verbose diagnostic message. Removed by the compiler unless <c>LPW_LOG_VERBOSE</c> is defined.</summary>
        /// <param name="category">Short subsystem name such as <c>Bake</c> or <c>Stream</c>; may be null.</param>
        /// <param name="message">The message text.</param>
        /// <param name="context">Optional Unity object highlighted when the message is clicked.</param>
        [Conditional(VerboseSymbol)]
        public static void Verbose(string category, string message, Object context = null)
        {
            Debug.Log(Format(WorldLogLevel.Verbose, category, message), context);
        }

        /// <summary>Logs an informational message.</summary>
        /// <param name="category">Short subsystem name; may be null.</param>
        /// <param name="message">The message text.</param>
        /// <param name="context">Optional Unity object highlighted when the message is clicked.</param>
        public static void Info(string category, string message, Object context = null)
        {
            Debug.Log(Format(WorldLogLevel.Info, category, message), context);
        }

        /// <summary>Logs a warning.</summary>
        /// <param name="category">Short subsystem name; may be null.</param>
        /// <param name="message">The message text.</param>
        /// <param name="context">Optional Unity object highlighted when the message is clicked.</param>
        public static void Warning(string category, string message, Object context = null)
        {
            Debug.LogWarning(Format(WorldLogLevel.Warning, category, message), context);
        }

        /// <summary>Logs an error.</summary>
        /// <param name="category">Short subsystem name; may be null.</param>
        /// <param name="message">The message text.</param>
        /// <param name="context">Optional Unity object highlighted when the message is clicked.</param>
        public static void Error(string category, string message, Object context = null)
        {
            Debug.LogError(Format(WorldLogLevel.Error, category, message), context);
        }

        /// <summary>Logs an exception as an error, keeping its stack trace.</summary>
        /// <param name="category">Short subsystem name; may be null.</param>
        /// <param name="exception">The exception to log.</param>
        /// <param name="context">Optional Unity object highlighted when the message is clicked.</param>
        public static void Exception(string category, Exception exception, Object context = null)
        {
            Debug.LogError(Format(WorldLogLevel.Error, category, exception?.Message), context);
            if (exception != null)
            {
                Debug.LogException(exception, context);
            }
        }

        /// <summary>Formats a message exactly as the logger writes it.</summary>
        /// <param name="level">Message severity. Verbose messages are tagged with <c>(v)</c>.</param>
        /// <param name="category">Short subsystem name; may be null or empty.</param>
        /// <param name="message">The message text.</param>
        /// <returns>For example <c>[LPW:Bake] Baked 12 chunks</c>.</returns>
        public static string Format(WorldLogLevel level, string category, string message)
        {
            string head = string.IsNullOrEmpty(category) ? Prefix : "[Geoshift:" + category + "]";
            return level == WorldLogLevel.Verbose ? head + " (v) " + message : head + " " + message;
        }
    }
}
