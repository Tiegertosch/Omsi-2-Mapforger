using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace OmsiMapEditor.UI
{
    internal static class LinuxFileDialog
    {
        public static string OpenFile(string title, string filter, string initialDirectory)
        {
            var folder = Directory.Exists(initialDirectory) ? Path.GetFullPath(initialDirectory) : null;
            if (folder != null && !folder.EndsWith("/", StringComparison.Ordinal))
                folder += "/";
            Run(FileSelectionArguments(false, title, filter, folder), out var path);
            return path;
        }

        public static string SaveFile(string title, string filter, string defaultExtension, string suggestedFileName)
        {
            if (!Run(FileSelectionArguments(true, title, filter, suggestedFileName), out var path) ||
                string.IsNullOrEmpty(defaultExtension) || Path.HasExtension(path))
                return path;

            // The save dialog only confirmed the path originally entered, not the one with the extension added.
            var withExtension = path + "." + defaultExtension;
            if (File.Exists(withExtension) && !Run(new[]
                {
                    "--question", "--no-markup", "--title=" + title, "--text=Replace this file?\n" + withExtension
                }, out _))
                return string.Empty;
            return withExtension;
        }

        internal static IReadOnlyList<string> FileSelectionArguments(bool save, string title, string filter, string fileName)
        {
            var arguments = new List<string> { "--file-selection", "--title=" + title };
            if (save)
            {
                arguments.Add("--save");
                arguments.Add("--confirm-overwrite");
            }
            if (!string.IsNullOrEmpty(fileName))
                arguments.Add("--filename=" + fileName);

            var parts = filter.Split('\0');
            for (var index = 0; index + 1 < parts.Length && parts[index + 1].Length > 0; index += 2)
            {
                var pattern = CaseInsensitivePattern(parts[index + 1]);
                arguments.Add("--file-filter=" + parts[index].Trim() + " | " + pattern);
            }
            return arguments;
        }

        private static string CaseInsensitivePattern(string windowsPattern)
        {
            var pattern = new StringBuilder();
            foreach (var mask in windowsPattern.Split(';'))
            {
                if (pattern.Length > 0)
                    pattern.Append(' ');
                if (mask == "*.*")
                {
                    pattern.Append('*');
                    continue;
                }

                // GTK globs are case-sensitive; the Windows filters use ASCII names and extensions.
                foreach (var character in mask)
                {
                    var lower = char.ToLowerInvariant(character);
                    if (lower >= 'a' && lower <= 'z')
                        pattern.Append('[').Append(lower).Append(char.ToUpperInvariant(lower)).Append(']');
                    else
                        pattern.Append(character);
                }
            }
            return pattern.ToString();
        }

        private static bool Run(IEnumerable<string> arguments, out string output)
        {
            var start = new ProcessStartInfo("zenity")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument);

            try
            {
                using (var process = Process.Start(start))
                {
                    var errorTask = process.StandardError.ReadToEndAsync();
                    output = process.StandardOutput.ReadToEnd();
                    process.WaitForExit();
                    var error = errorTask.GetAwaiter().GetResult();
                    if (process.ExitCode == 0)
                    {
                        if (output.EndsWith("\n", StringComparison.Ordinal))
                            output = output.Substring(0, output.Length - 1);
                        return true;
                    }
                    if (process.ExitCode != 1)
                        throw new InvalidOperationException("Zenity exited with code " + process.ExitCode + ": " + error.Trim());
                    output = string.Empty;
                    return false;
                }
            }
            catch (Win32Exception exception)
            {
                throw new InvalidOperationException("Could not start Zenity. Install the zenity package and make sure it is on PATH.", exception);
            }
        }
    }
}
