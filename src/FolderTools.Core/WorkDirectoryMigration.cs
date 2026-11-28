using System;
using System.IO;

namespace FolderTools.Core
{
    /// <summary>Moves legacy top-level data folders into FolderTools-wd without overwriting files.</summary>
    public static class WorkDirectoryMigration
    {
        private static readonly string[] ManagedFolders =
        {
            "remote-tools",
            "remote-config",
            "FolderTools_dlls",
            AppPaths.IconsFolderName
        };

        public static void MigrateLegacyDirectories(string baseDirectory)
        {
            if (string.IsNullOrWhiteSpace(baseDirectory))
                throw new ArgumentException("Base directory must not be empty.", nameof(baseDirectory));

            string workDirectory = AppPaths.WorkDirectory(baseDirectory);
            foreach (string folderName in ManagedFolders)
            {
                string source = Path.Combine(baseDirectory, folderName);
                if (!Directory.Exists(source)) continue;

                string destination = Path.Combine(workDirectory, folderName);
                string? destinationParent = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(destinationParent)) Directory.CreateDirectory(destinationParent);

                if (!Directory.Exists(destination))
                {
                    Directory.Move(source, destination);
                }
                else
                {
                    MergeDirectory(source, destination, Path.Combine(workDirectory, "_migration-backup", folderName));
                }
            }
        }

        private static void MergeDirectory(string source, string destination, string backupRoot)
        {
            Directory.CreateDirectory(destination);

            foreach (string sourceDirectory in Directory.GetDirectories(source))
            {
                string name = Path.GetFileName(sourceDirectory);
                string destinationDirectory = Path.Combine(destination, name);
                if (Directory.Exists(destinationDirectory))
                {
                    MergeDirectory(sourceDirectory, destinationDirectory, Path.Combine(backupRoot, name));
                }
                else
                {
                    Directory.Move(sourceDirectory, destinationDirectory);
                }
            }

            foreach (string sourceFile in Directory.GetFiles(source))
            {
                string name = Path.GetFileName(sourceFile);
                string destinationFile = Path.Combine(destination, name);
                if (!File.Exists(destinationFile))
                {
                    File.Move(sourceFile, destinationFile);
                }
                else if (FilesEqual(sourceFile, destinationFile))
                {
                    File.Delete(sourceFile);
                }
                else
                {
                    string backupFile = GetUnusedBackupPath(Path.Combine(backupRoot, name));
                    string? backupDirectory = Path.GetDirectoryName(backupFile);
                    if (!string.IsNullOrEmpty(backupDirectory)) Directory.CreateDirectory(backupDirectory);
                    File.Move(sourceFile, backupFile);
                }
            }

            Directory.Delete(source, false);
        }

        private static string GetUnusedBackupPath(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
            string directory = Path.GetDirectoryName(path) ?? string.Empty;
            string fileName = Path.GetFileNameWithoutExtension(path);
            string extension = Path.GetExtension(path);
            for (int suffix = 1; ; suffix++)
            {
                string candidate = Path.Combine(directory, fileName + "-" + suffix + extension);
                if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
            }
        }

        private static bool FilesEqual(string left, string right)
        {
            var leftInfo = new FileInfo(left);
            var rightInfo = new FileInfo(right);
            if (leftInfo.Length != rightInfo.Length) return false;

            using (FileStream leftStream = File.OpenRead(left))
            using (FileStream rightStream = File.OpenRead(right))
            {
                byte[] leftBuffer = new byte[8192];
                byte[] rightBuffer = new byte[8192];
                while (true)
                {
                    int leftRead = leftStream.Read(leftBuffer, 0, leftBuffer.Length);
                    int rightRead = rightStream.Read(rightBuffer, 0, rightBuffer.Length);
                    if (leftRead != rightRead) return false;
                    if (leftRead == 0) return true;
                    for (int i = 0; i < leftRead; i++)
                    {
                        if (leftBuffer[i] != rightBuffer[i]) return false;
                    }
                }
            }
        }
    }
}
