using System;
using System.IO;

namespace LowPolyWorldbuilder.Data
{
    /// <summary>
    /// Atomic file writes (NF-Q01): the content goes to <c>path.tmp</c> first and then replaces the file, keeping the
    /// previous version as <c>path.bak</c>. A failure at any point leaves the previous file intact.
    /// </summary>
    public static class AtomicFile
    {
        /// <summary>Suffix of the temporary file.</summary>
        public const string TempSuffix = ".tmp";

        /// <summary>Suffix of the backup of the previous version.</summary>
        public const string BackupSuffix = ".bak";

        /// <summary>Writes <paramref name="content"/> to <paramref name="path"/> atomically.</summary>
        /// <param name="path">Target file.</param>
        /// <param name="content">Complete new content.</param>
        /// <param name="afterTempWritten">Test hook called after the temporary file is complete and before it replaces
        /// the target; throwing from it simulates a crash.</param>
        public static void Write(string path, ReadOnlySpan<byte> content, Action<string> afterTempWritten = null)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string temp = path + TempSuffix;
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(content);
                stream.Flush(true);
            }

            afterTempWritten?.Invoke(temp);

            if (File.Exists(path))
            {
                File.Replace(temp, path, path + BackupSuffix, true);
            }
            else
            {
                File.Move(temp, path);
            }
        }

        /// <summary>Deletes a file together with its backup and any leftover temporary file.</summary>
        public static void Delete(string path)
        {
            File.Delete(path);
            File.Delete(path + BackupSuffix);
            File.Delete(path + TempSuffix);
        }
    }
}
