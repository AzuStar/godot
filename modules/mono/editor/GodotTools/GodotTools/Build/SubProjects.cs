using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Godot;
using GodotTools.Internals;
using GodotTools.ProjectEditor;
using Microsoft.VisualStudio.SolutionPersistence;
using Microsoft.VisualStudio.SolutionPersistence.Serializer;

namespace GodotTools.Build
{
    /// <summary>
    /// Godot C# sub-projects: C# projects that use Godot.NET.Sdk and are located inside the Godot project
    /// directory, but not at its root (e.g. 'res://addons/my_addon/MyAddon.csproj').
    /// Each sub-project is built into its own assembly, which the editor loads and hot-reloads independently.
    /// Sub-projects referenced by the main project are exported with it. Sub-projects that aren't referenced
    /// by the main project are only loaded in the editor (e.g. editor plugins).
    /// </summary>
    public static class SubProjects
    {
        private const string BuildSolutionName = "GodotProjects";

        /// <summary>
        /// Returns the paths of the C# sub-projects in the Godot project directory.
        /// Directories that Godot ignores (hidden directories, or those containing a '.gdignore' file) are skipped.
        /// </summary>
        public static List<string> Find()
        {
            var result = new List<string>();

            string projectDir = Path.GetFullPath(ProjectSettings.GlobalizePath("res://"));
            string mainProjectPath = Path.GetFullPath(GodotSharpDirs.ProjectCsProjPath);

            var visited = new HashSet<string>(OperatingSystem.IsWindows() ?
                StringComparer.OrdinalIgnoreCase :
                StringComparer.Ordinal);

            var stack = new Stack<string>();
            stack.Push(projectDir);

            while (stack.Count > 0)
            {
                string dir = stack.Pop();

                try
                {
                    var dirInfo = new DirectoryInfo(dir);

                    // Avoid symlink loops.
                    string realDir = dirInfo.LinkTarget != null ?
                        dirInfo.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? dir :
                        dir;
                    if (!visited.Add(realDir))
                        continue;

                    if (dir != projectDir && System.IO.File.Exists(Path.Combine(dir, ".gdignore")))
                        continue;

                    foreach (var file in dirInfo.EnumerateFiles("*.csproj"))
                    {
                        if (string.Equals(file.FullName, mainProjectPath, StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (dir == projectDir)
                            continue; // Projects at the root of the Godot project are not sub-projects.

                        if (UsesGodotSdk(file.FullName))
                            result.Add(file.FullName);
                    }

                    foreach (var subDir in dirInfo.EnumerateDirectories())
                    {
                        if (subDir.Name.StartsWith('.'))
                            continue;

                        stack.Push(subDir.FullName);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Skip directories we can't read.
                }
            }

            result.Sort(StringComparer.Ordinal);
            return result;
        }

        private static bool UsesGodotSdk(string projectPath)
        {
            try
            {
                return System.IO.File.ReadAllText(projectPath)
                    .Contains("Godot.NET.Sdk", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>
        /// Generates the solution used by the editor to build the main project and all the sub-projects with
        /// a single build, including the sub-projects that are not referenced by the main project.
        /// </summary>
        /// <returns>The path of the generated solution.</returns>
        public static string GenerateBuildSolution(IReadOnlyCollection<string> subProjectPaths)
        {
            string slnDir = Path.Combine(GodotSharpDirs.ProjectBaseOutputPath, "..");
            slnDir = Path.GetFullPath(slnDir);
            System.IO.Directory.CreateDirectory(slnDir);

            var solution = new DotNetSolution(BuildSolutionName, slnDir);

            var configs = new List<string> { "Debug", "ExportDebug", "ExportRelease" };

            foreach (string projectPath in new[] { GodotSharpDirs.ProjectCsProjPath }.Concat(subProjectPaths))
            {
                string name = Path.GetFileNameWithoutExtension(projectPath);

                // Avoid conflicts between projects with the same name, the build will report the actual problem.
                string uniqueName = name;
                for (int i = 2; solution.HasProject(uniqueName); i++)
                    uniqueName = $"{name}{i.ToString(CultureInfo.InvariantCulture)}";

                solution.AddNewProject(uniqueName, new DotNetSolution.ProjectInfo(
                    GuidFromPath(projectPath),
                    Path.GetRelativePath(slnDir, projectPath),
                    configs));
            }

            solution.Save(onlyIfChanged: true);

            return Path.Combine(slnDir, BuildSolutionName + ".sln");
        }

        private static string GuidFromPath(string path)
        {
            byte[] hash = MD5.HashData(Encoding.UTF8.GetBytes(path.Replace('\\', '/')));
            return new Guid(hash).ToString().ToUpperInvariant();
        }

        /// <summary>
        /// Upgrades the sub-projects to the current Godot.NET.Sdk, like it's done for the main project.
        /// </summary>
        public static void UpgradeIfNeeded(IEnumerable<string> subProjectPaths)
        {
            foreach (string projectPath in subProjectPaths)
            {
                try
                {
                    var msbuildProject = ProjectUtils.Open(projectPath)
                                         ?? throw new InvalidOperationException("Cannot open C# project.");

                    ProjectUtils.UpgradeSubProjectIfNeeded(msbuildProject);

                    if (msbuildProject.HasUnsavedChanges)
                    {
                        // Save a copy of the project before replacing it
                        GodotTools.Core.FileUtils.SaveBackupCopy(projectPath);

                        msbuildProject.Save();
                    }
                }
                catch (Exception e)
                {
                    GD.PushError($"Failed to upgrade C# sub-project '{projectPath}': {e}");
                }
            }
        }

        /// <summary>
        /// Adds the sub-projects that are missing from the solution, so they are available in IDEs.
        /// </summary>
        public static void AddMissingToSolution(IReadOnlyCollection<string> subProjectPaths, string slnPath)
        {
            if (subProjectPaths.Count == 0 || !System.IO.File.Exists(slnPath))
                return;

            try
            {
                ISolutionSerializer? serializer = SolutionSerializers.GetSerializerByMoniker(slnPath);
                if (serializer is null)
                    return;

                string slnDir = Path.GetDirectoryName(slnPath)!;

                var solution = serializer.OpenAsync(slnPath, CancellationToken.None).Result;

                var existing = new HashSet<string>(
                    solution.SolutionProjects.Select(p => NormalizePath(Path.GetFullPath(p.FilePath, slnDir))),
                    OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

                var missing = subProjectPaths.Where(p => !existing.Contains(NormalizePath(p))).ToList();

                if (missing.Count == 0)
                    return;

                // Use the separator conventionally used by each format: '/' for '.slnx' and '\' for '.sln'.
                bool isSlnx = slnPath.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase);

                foreach (string projectPath in missing)
                {
                    string relativePath = Path.GetRelativePath(slnDir, projectPath);
                    relativePath = isSlnx ? relativePath.Replace('\\', '/') : relativePath.Replace('/', '\\');
                    solution.AddProject(relativePath);
                }

                serializer.SaveAsync(slnPath, solution, CancellationToken.None).Wait();

                foreach (string projectPath in missing)
                {
                    GD.Print($"Added C# sub-project '{ProjectSettings.LocalizePath(projectPath)}' to solution '{slnPath}'.");
                }
            }
            catch (Exception e)
            {
                GD.PushWarning($"Failed to add the C# sub-projects to solution '{slnPath}': {e.Message}");
            }

            static string NormalizePath(string path) => Path.GetFullPath(path).Replace('\\', '/');
        }

        /// <summary>
        /// Returns the sub-project, from the given list, that contains the given file.
        /// </summary>
        public static string? GetSubProjectContainingFile(IEnumerable<string> subProjectPaths, string filePath)
        {
            string fullPath = Path.GetFullPath(ProjectSettings.GlobalizePath(filePath)).Replace('\\', '/');

            string? best = null;
            int bestLength = -1;

            foreach (string projectPath in subProjectPaths)
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(projectPath))!.Replace('\\', '/') + "/";

                if (fullPath.StartsWith(dir, OperatingSystem.IsWindows() ?
                        StringComparison.OrdinalIgnoreCase :
                        StringComparison.Ordinal) && dir.Length > bestLength)
                {
                    best = projectPath;
                    bestLength = dir.Length;
                }
            }

            return best;
        }

        /// <summary>
        /// Returns the assembly name of a sub-project, from the manifest written when it was last built.
        /// Falls back to the project file name.
        /// </summary>
        public static string GetAssemblyName(string subProjectPath)
        {
            string name = Path.GetFileNameWithoutExtension(subProjectPath);
            string manifestPath = Path.Combine(GodotSharpDirs.ProjectSubProjectsOutputPath, name,
                "godot_subproject.manifest");

            try
            {
                if (System.IO.File.Exists(manifestPath))
                {
                    foreach (string line in System.IO.File.ReadAllLines(manifestPath))
                    {
                        if (line.StartsWith("assembly_name=", StringComparison.Ordinal))
                            return line["assembly_name=".Length..].Trim();
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Fallback to the project name.
            }

            return name;
        }
    }
}
