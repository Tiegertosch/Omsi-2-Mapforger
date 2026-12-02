using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OmsiMapEditor.OMSI
{
    /// <summary>
    /// A project's working copy of an OMSI map. Edited files are saved into the workspace folder and read from there;
    /// every other file is read from the original map, which is never written. See ADR 009.
    /// </summary>
    public sealed class OmsiMapWorkspace : IOmsiFileSource
    {
        // Counts the saves and reverts of each file, as file times may not tell two quick saves apart.
        private readonly Dictionary<string, long> versions = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private long lastVersion;
        // Files of the original map this project takes away (a deleted line): listed in the project data folder, the original stays as it is.
        private HashSet<string> deleted;
        private int readCount;
        private int writeCount;

        public OmsiMapWorkspace(string sourceMapFolder, string workspaceFolder)
        {
            if (string.IsNullOrWhiteSpace(sourceMapFolder) || !Directory.Exists(sourceMapFolder))
                throw new DirectoryNotFoundException("The original map folder does not exist: " + sourceMapFolder);
            if (string.IsNullOrWhiteSpace(workspaceFolder))
                throw new ArgumentException("A workspace folder is required.", nameof(workspaceFolder));

            RootPath = Path.GetFullPath(sourceMapFolder);
            WorkspacePath = Path.GetFullPath(workspaceFolder);
            if (OmsiRelativePath.IsSameOrInside(WorkspacePath, RootPath) || OmsiRelativePath.IsSameOrInside(RootPath, WorkspacePath))
                throw new ArgumentException("The workspace must be outside the original map folder and must not contain it.", nameof(workspaceFolder));
        }

        /// <summary>The original map folder; read only.</summary>
        public string RootPath { get; }

        /// <summary>The project's folder holding edited files.</summary>
        public string WorkspacePath { get; }

        /// <summary>How many files were read through <see cref="ReadAllBytes"/> and <see cref="ReadOriginalBytes"/>, for tests of how often a step reads.</summary>
        internal int ReadCount => System.Threading.Volatile.Read(ref readCount);

        /// <summary>How many saves, reverts and deletions were asked for, for tests of how often a step writes.</summary>
        public int WriteCount => System.Threading.Volatile.Read(ref writeCount);

        /// <summary>Workspace folder for a project file: <c>Name.omproj</c> uses <c>Name.workspace</c> next to it.</summary>
        public static string FolderForProject(string projectFilePath)
        {
            var fullPath = Path.GetFullPath(projectFilePath);
            return Path.Combine(Path.GetDirectoryName(fullPath), Path.GetFileNameWithoutExtension(fullPath) + ".workspace");
        }

        private string DeletedListPath => Path.Combine(WorkspacePath, OmsiMapExporter.ProjectDataFolder, "deleted.txt");

        private HashSet<string> Deleted()
        {
            if (deleted != null)
                return deleted;
            deleted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(DeletedListPath))
                foreach (var line in File.ReadAllLines(DeletedListPath))
                    if (line.Trim().Length > 0)
                        deleted.Add(OmsiRelativePath.Normalize(line));
            return deleted;
        }

        private void SaveDeleted()
        {
            var path = DeletedListPath;
            if (Deleted().Count == 0)
            {
                if (File.Exists(path))
                    File.Delete(path);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllLines(path, Deleted().OrderBy(entry => entry, StringComparer.OrdinalIgnoreCase));
        }

        /// <summary>True when the project takes this file of the original map away.</summary>
        public bool IsDeleted(string relativePath)
        {
            return Deleted().Contains(OmsiRelativePath.Normalize(relativePath));
        }

        /// <summary>Relative paths of the original map's files this project takes away, sorted.</summary>
        public List<string> DeletedFiles()
        {
            return Deleted().OrderBy(entry => entry, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// Takes a file away: an edited or made copy goes, and a file the original map has is no longer read or exported. The original is not touched.
        /// A later <see cref="Save(string, byte[])"/> brings the file back.
        /// </summary>
        public void Delete(string relativePath)
        {
            System.Threading.Interlocked.Increment(ref writeCount);
            var edited = EditedFile(relativePath);
            Count(relativePath);
            if (edited != null)
                File.Delete(edited);
            if (OriginalFile(relativePath) != null && Deleted().Add(OmsiRelativePath.Normalize(relativePath)))
                SaveDeleted();
        }

        private void Restore(string relativePath)
        {
            if (Deleted().Remove(OmsiRelativePath.Normalize(relativePath)))
                SaveDeleted();
        }

        public bool FileExists(string relativePath)
        {
            if (IsDeleted(relativePath))
                return false;
            return EditedFile(relativePath) != null || OriginalFile(relativePath) != null;
        }

        public byte[] ReadAllBytes(string relativePath)
        {
            if (IsDeleted(relativePath))
                throw new FileNotFoundException("The project took this file away.", relativePath);
            System.Threading.Interlocked.Increment(ref readCount);
            var file = EditedFile(relativePath) ?? OriginalFile(relativePath);
            if (file == null)
                throw new FileNotFoundException("The map file is missing or its path is ambiguous.", OmsiRelativePath.Resolve(RootPath, relativePath));
            return File.ReadAllBytes(file);
        }

        /// <summary>Files of the original map and the workspace together; edited copies are listed once.</summary>
        public IReadOnlyList<string> EnumerateFiles(string relativeFolder, string searchPattern, bool recursive)
        {
            var result = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            OmsiRelativePath.AddFiles(RootPath, relativeFolder, searchPattern, recursive, result);
            OmsiRelativePath.AddFiles(WorkspacePath, relativeFolder, searchPattern, recursive, result);
            result.RemoveWhere(path => path.EndsWith(".mapforge-tmp", StringComparison.OrdinalIgnoreCase));
            if (Deleted().Count > 0)
                result.RemoveWhere(path => Deleted().Contains(OmsiRelativePath.Normalize(path)));
            return new List<string>(result);
        }

        /// <summary>A file as the original map has it, whatever the workspace holds; null when the original has no such file.</summary>
        public byte[] ReadOriginalBytes(string relativePath)
        {
            System.Threading.Interlocked.Increment(ref readCount);
            var original = OriginalFile(relativePath);
            return original == null ? null : File.ReadAllBytes(original);
        }

        /// <summary>
        /// Text that changes whenever the file read for a path changes: by a save or revert through this workspace, or on
        /// disk in size or time. Null when there is no such file. Lets readers keep what they read from unchanged files.
        /// </summary>
        public string Stamp(string relativePath)
        {
            if (IsDeleted(relativePath))
                return null;
            var edited = EditedFile(relativePath);
            var path = edited ?? OriginalFile(relativePath);
            if (path == null)
                return null;
            var file = new FileInfo(path);
            if (!file.Exists)
                return null;
            long version;
            lock (versions)
                versions.TryGetValue(OmsiRelativePath.Normalize(relativePath), out version);
            return (edited != null ? "w" : "o") + version.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" +
                   file.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" +
                   file.LastWriteTimeUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        public bool IsModified(string relativePath)
        {
            return EditedFile(relativePath) != null || IsDeleted(relativePath);
        }

        /// <summary>Relative paths of all edited files, sorted.</summary>
        public List<string> ModifiedFiles()
        {
            var result = new List<string>();
            if (!Directory.Exists(WorkspacePath))
                return result;

            foreach (var path in Directory.GetFiles(WorkspacePath, "*", SearchOption.AllDirectories))
            {
                if (path.EndsWith(".mapforge-tmp", StringComparison.OrdinalIgnoreCase) || string.Equals(path, DeletedListPath, StringComparison.OrdinalIgnoreCase))
                    continue;
                result.Add(path.Substring(WorkspacePath.Length).TrimStart(Path.DirectorySeparatorChar));
            }
            result.AddRange(Deleted().Where(path => !result.Contains(path, StringComparer.OrdinalIgnoreCase)));

            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        /// <summary>
        /// Saves an edited file into the workspace. The original map is not touched. Content identical to the
        /// original removes the workspace copy instead, so undoing every edit leaves nothing behind.
        /// </summary>
        public void Save(string relativePath, byte[] bytes)
        {
            if (bytes == null)
                throw new ArgumentNullException(nameof(bytes));

            System.Threading.Interlocked.Increment(ref writeCount);
            Restore(relativePath);
            var original = OriginalFile(relativePath);
            if (original != null && SameBytes(File.ReadAllBytes(original), bytes))
            {
                RevertCopy(relativePath);
                return;
            }

            var target = EditedFile(relativePath) ?? OmsiRelativePath.ResolveNewFile(WorkspacePath, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            // Write next to the target first so an interrupted save never leaves a half-written file.
            var temporary = target + ".mapforge-tmp";
            File.WriteAllBytes(temporary, bytes);
            Count(relativePath);
            if (File.Exists(target))
                File.Delete(target);
            File.Move(temporary, target);
        }

        public void Save(string relativePath, OmsiRecordFile file)
        {
            if (file == null)
                throw new ArgumentNullException(nameof(file));
            Save(relativePath, file.ToBytes());
        }

        /// <summary>Discards the edited copy of a file, so the original is read again.</summary>
        public void Revert(string relativePath)
        {
            System.Threading.Interlocked.Increment(ref writeCount);
            RevertCopy(relativePath);
        }

        private void RevertCopy(string relativePath)
        {
            var edited = EditedFile(relativePath);
            Count(relativePath);
            Restore(relativePath);
            if (edited != null)
                File.Delete(edited);
        }

        private void Count(string relativePath)
        {
            lock (versions)
                versions[OmsiRelativePath.Normalize(relativePath)] = ++lastVersion;
        }

        private static bool SameBytes(byte[] first, byte[] second)
        {
            if (first.Length != second.Length)
                return false;
            for (var index = 0; index < first.Length; index++)
                if (first[index] != second[index])
                    return false;
            return true;
        }

        private string EditedFile(string relativePath)
        {
            return OmsiRelativePath.ResolveExistingFile(WorkspacePath, relativePath);
        }

        private string OriginalFile(string relativePath)
        {
            return OmsiRelativePath.ResolveExistingFile(RootPath, relativePath);
        }
    }
}
