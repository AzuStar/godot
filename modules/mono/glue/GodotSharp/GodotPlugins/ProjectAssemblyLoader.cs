using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Godot;
using Godot.Bridge;
using Environment = System.Environment;
using FileAccess = System.IO.FileAccess;

namespace GodotPlugins
{
    /// <summary>
    /// Loads the assemblies of the C# projects of a Godot project: the main C# project (at the root of the
    /// Godot project) and the Godot C# sub-projects (C# projects nested in the Godot project, which are
    /// discovered through the manifest that Godot.NET.Sdk writes when building them).
    /// Each project assembly is loaded in its own assembly load context, so projects can be unloaded and
    /// reloaded independently: when the assembly of a project changes, only that project and the projects
    /// that depend on it are reloaded.
    /// </summary>
    internal sealed class ProjectAssemblyLoader
    {
        // Must be kept in sync with Godot.NET.Sdk (Sdk.targets).
        private const string SubProjectManifestFileName = "godot_subproject.manifest";

        private static readonly string[] SubProjectsDirPath = { ".godot", "mono", "temp", "projects" };

        // IMPORTANT:
        // Keeping strong references to the AssemblyLoadContext (our PluginLoadContext) prevents
        // it from being unloaded. To avoid issues, we wrap the reference in this class, and mark
        // all the methods that access it as non-inlineable. This way we prevent local references
        // (either real or introduced by the JIT) to escape the scope of these methods due to
        // inlining, which could keep the AssemblyLoadContext alive while trying to unload.
        private sealed class ContextWrapper
        {
            private PluginLoadContext? _context;
            private readonly WeakReference _weakReference;

            public string Name { get; }

            private ContextWrapper(PluginLoadContext context)
            {
                _context = context;
                _weakReference = new WeakReference(context, trackResurrection: true);
                Name = context.Name ?? string.Empty;
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            public static ContextWrapper Create(string assemblyPath, ICollection<string> sharedAssemblies,
                AssemblyLoadContext mainLoadContext, bool isCollectible, Func<AssemblyName, Assembly?> resolvingHook)
            {
                return new ContextWrapper(new PluginLoadContext(assemblyPath, sharedAssemblies, mainLoadContext,
                    isCollectible, resolvingHook));
            }

            public bool IsCollectible
            {
                [MethodImpl(MethodImplOptions.NoInlining)]
                // If _context is null we already started unloading, so it was collectible.
                get => _context?.IsCollectible ?? true;
            }

            public bool IsAlive
            {
                [MethodImpl(MethodImplOptions.NoInlining)]
                get => _weakReference.IsAlive;
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            public Assembly LoadFromAssemblyName(AssemblyName assemblyName)
            {
                if (_context == null)
                    throw new InvalidOperationException($"The assembly load context '{Name}' is unloading.");
                return _context.LoadFromAssemblyName(assemblyName);
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            public Assembly? FindLoadedAssembly(string assemblyName)
            {
                if (_context == null)
                    return null;

                foreach (var assembly in _context.Assemblies)
                {
                    if (string.Equals(assembly.GetName().Name, assemblyName, StringComparison.OrdinalIgnoreCase))
                        return assembly;
                }

                return null;
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            public string? ResolveAssemblyToPath(AssemblyName assemblyName) =>
                _context?.ResolveAssemblyToPath(assemblyName);

            [MethodImpl(MethodImplOptions.NoInlining)]
            public AssemblyLoadContext? GetContext() => _context;

            [MethodImpl(MethodImplOptions.NoInlining)]
            public void Unload()
            {
                _context?.Unload();
                _context = null;
            }
        }

        private sealed class Project
        {
            public Project(string assemblyName, bool isMain)
            {
                AssemblyName = assemblyName;
                IsMain = isMain;
            }

            public string AssemblyName { get; }
            public bool IsMain { get; }

            // Updated on every discovery.
            public string AssemblyPath = string.Empty;
            public string? ProjectFilePath;
            public bool Discovered;

            // Load state.
            public ContextWrapper? Context;
            public string? LoadedAssemblyPath;
            public DateTime LoadedWriteTime;
            // Write time of the assembly file the last time it couldn't be loaded,
            // or when changes were skipped, to avoid retrying until the file changes.
            public DateTime? IgnoredWriteTime;
            public bool IgnoreRemoval;

            // Assembly names of the other projects this project depends on.
            public readonly HashSet<string> Dependencies = new(StringComparer.OrdinalIgnoreCase);

            public bool IsLoaded => Context != null;

            public override string ToString() => AssemblyName;
        }

        private sealed class SubProjectManifest
        {
            public DateTime WriteTime;
            public string? AssemblyName;
            public string? ProjectPath;
            public string? AssemblyPath;
        }

        private readonly object _lock = new();
        private readonly Dictionary<string, Project> _projects = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, SubProjectManifest> _manifestCache = new(StringComparer.Ordinal);
        private readonly HashSet<string> _reportedProblems = new(StringComparer.Ordinal);
        private readonly List<ContextWrapper> _unloadingContexts = new();

        private readonly ICollection<string> _sharedAssemblies;
        private readonly AssemblyLoadContext _mainLoadContext;
        private readonly bool _editorHint;

        private string? _mainAssemblyPath;
        private string? _mainAssemblyName;
        private string? _projectDir;

        private List<Project>? _pendingUnload;
        private bool _forceFullReload;

        // Sets of projects (see GetReloadSetKey) for which a partial reload failed, because other projects that were
        // kept loaded still referenced them (e.g. a library shared between projects that caches their types).
        // Reloading the same set again would fail the same way, so a full reload is done directly instead.
        private readonly HashSet<string> _failedPartialReloads = new(StringComparer.OrdinalIgnoreCase);
        private string? _pendingReloadKey;

        // Partial reloads give up sooner, as a full reload is done right after if they fail.
        private const int PartialReloadUnloadTimeoutMs = 500;
        private const int FullReloadUnloadTimeoutMs = 1000;

        private static string GetReloadSetKey(IEnumerable<Project> projects) =>
            string.Join("|", projects.Select(p => p.AssemblyName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase));

        public ProjectAssemblyLoader(ICollection<string> sharedAssemblies, AssemblyLoadContext mainLoadContext,
            bool editorHint)
        {
            _sharedAssemblies = sharedAssemblies;
            _mainLoadContext = mainLoadContext;
            _editorHint = editorHint;
        }

        private static bool? _isVerbose;

        private static bool IsVerbose
        {
            get
            {
                if (_isVerbose == null)
                {
                    try
                    {
                        _isVerbose = OS.IsStdOutVerbose();
                    }
                    catch (Exception)
                    {
                        return false;
                    }
                }

                return _isVerbose.Value;
            }
        }

        private static void PrintVerbose(string message)
        {
            if (IsVerbose)
                GD.Print(message);
        }

        private void ReportProblemOnce(string key, string message)
        {
            if (_reportedProblems.Add(key))
                GD.PushError(message);
        }

        // ---------------------------------------------------------------------------------------------------------
        // Discovery
        // ---------------------------------------------------------------------------------------------------------

        private void Discover()
        {
            foreach (var project in _projects.Values)
                project.Discovered = false;

            if (_mainAssemblyPath != null && _mainAssemblyName != null)
            {
                var main = GetOrAddProject(_mainAssemblyName, isMain: true);
                if (main != null)
                {
                    main.AssemblyPath = _mainAssemblyPath;
                    main.ProjectFilePath = null;
                    // Like before sub-projects were supported, a missing main assembly is not considered a change.
                    main.Discovered = main.IsLoaded || File.Exists(_mainAssemblyPath);
                }
            }

            if (_projectDir == null)
                return;

            string subProjectsDir = Path.Combine(_projectDir, Path.Combine(SubProjectsDirPath));

            if (!Directory.Exists(subProjectsDir))
                return;

            IEnumerable<string> subProjectDirs;
            try
            {
                subProjectDirs = Directory.EnumerateDirectories(subProjectsDir).OrderBy(d => d, StringComparer.Ordinal)
                    .ToArray();
            }
            catch (Exception e)
            {
                ReportProblemOnce("enumerate:" + subProjectsDir,
                    $".NET: Failed to look for C# sub-projects in '{subProjectsDir}': {e.Message}");
                return;
            }

            foreach (string subProjectDir in subProjectDirs)
            {
                string manifestPath = Path.Combine(subProjectDir, SubProjectManifestFileName);

                var manifest = ReadSubProjectManifest(manifestPath);
                if (manifest == null)
                    continue;

                string projectFilePath = Path.GetFullPath(Path.Combine(_projectDir, manifest.ProjectPath!));

                // The sub-project was deleted (or moved, in which case it will have a new manifest once built).
                if (!File.Exists(projectFilePath))
                    continue;

                string assemblyPath = Path.GetFullPath(Path.Combine(_projectDir, manifest.AssemblyPath!));
                string assemblyName = manifest.AssemblyName!;

                if (string.Equals(assemblyName, _mainAssemblyName, StringComparison.OrdinalIgnoreCase))
                {
                    ReportProblemOnce("main-name:" + projectFilePath,
                        $".NET: The C# sub-project '{projectFilePath}' has the same assembly name as the main C# project ('{assemblyName}'). The sub-project will not be loaded.");
                    continue;
                }

                var project = GetOrAddProject(assemblyName, isMain: false);
                if (project == null)
                    continue;

                if (project.Discovered)
                {
                    ReportProblemOnce("duplicate:" + assemblyName + ":" + projectFilePath,
                        $".NET: Multiple C# sub-projects have the assembly name '{assemblyName}' ('{project.ProjectFilePath}' and '{projectFilePath}'). Only the first one will be loaded.");
                    continue;
                }

                project.AssemblyPath = assemblyPath;
                project.ProjectFilePath = projectFilePath;
                project.Discovered = true;
                project.IgnoreRemoval = false;
            }
        }

        private Project? GetOrAddProject(string assemblyName, bool isMain)
        {
            if (_projects.TryGetValue(assemblyName, out var project))
            {
                if (project.IsMain == isMain)
                    return project;

                if (project.IsLoaded)
                {
                    // The assembly name changed between main and sub-project. The loaded one must be unloaded first.
                    return null;
                }

                _projects.Remove(assemblyName);
            }

            project = new Project(assemblyName, isMain);
            _projects.Add(assemblyName, project);
            return project;
        }

        private SubProjectManifest? ReadSubProjectManifest(string manifestPath)
        {
            DateTime writeTime;

            try
            {
                if (!File.Exists(manifestPath))
                {
                    _manifestCache.Remove(manifestPath);
                    return null;
                }

                writeTime = File.GetLastWriteTimeUtc(manifestPath);

                if (_manifestCache.TryGetValue(manifestPath, out var cached) && cached.WriteTime == writeTime)
                    return cached.AssemblyName != null ? cached : null;

                var manifest = new SubProjectManifest { WriteTime = writeTime };

                foreach (string rawLine in File.ReadAllLines(manifestPath))
                {
                    string line = rawLine.Trim();
                    if (line.Length == 0 || line.StartsWith('#'))
                        continue;

                    int separator = line.IndexOf('=', StringComparison.Ordinal);
                    if (separator <= 0)
                        continue;

                    string key = line[..separator].Trim();
                    string value = line[(separator + 1)..].Trim();

                    switch (key)
                    {
                        case "assembly_name":
                            manifest.AssemblyName = value;
                            break;
                        case "project_path":
                            manifest.ProjectPath = value;
                            break;
                        case "assembly_path":
                            manifest.AssemblyPath = value;
                            break;
                    }
                }

                if (string.IsNullOrEmpty(manifest.AssemblyName) || string.IsNullOrEmpty(manifest.ProjectPath) ||
                    string.IsNullOrEmpty(manifest.AssemblyPath))
                {
                    manifest.AssemblyName = null;
                    ReportProblemOnce("manifest:" + manifestPath + ":" + writeTime.Ticks,
                        $".NET: Invalid C# sub-project manifest: '{manifestPath}'.");
                }

                _manifestCache[manifestPath] = manifest;
                return manifest.AssemblyName != null ? manifest : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The manifest may be being written. It will be read again next time.
                return null;
            }
        }

        private static IEnumerable<string> ReadAssemblyReferences(string assemblyPath)
        {
            var references = new List<string>();

            try
            {
                using var stream = File.Open(assemblyPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var peReader = new PEReader(stream);
                var metadataReader = peReader.GetMetadataReader();

                foreach (var handle in metadataReader.AssemblyReferences)
                {
                    var reference = metadataReader.GetAssemblyReference(handle);
                    references.Add(metadataReader.GetString(reference.Name));
                }
            }
            catch (Exception e)
            {
                PrintVerbose($".NET: Could not read the references of assembly '{assemblyPath}': {e.Message}");
            }

            return references;
        }

        private static DateTime? GetWriteTime(string path)
        {
            try
            {
                return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        private bool IsLoadable(Project project, out DateTime writeTime)
        {
            writeTime = default;

            if (!project.Discovered || project.IsLoaded)
                return false;

            var time = GetWriteTime(project.AssemblyPath);
            if (time == null || time == project.IgnoredWriteTime)
                return false;

            writeTime = time.Value;
            return true;
        }

        private bool HasChanged(Project project)
        {
            if (!project.IsLoaded)
                return false;

            if (!project.Discovered)
                return !project.IgnoreRemoval;

            if (!string.Equals(project.AssemblyPath, project.LoadedAssemblyPath, StringComparison.Ordinal))
                return true;

            // Like before sub-projects were supported, a deleted assembly is not considered a change.
            var writeTime = GetWriteTime(project.AssemblyPath);
            return writeTime != null && writeTime != project.LoadedWriteTime && writeTime != project.IgnoredWriteTime;
        }

        // ---------------------------------------------------------------------------------------------------------
        // Loading
        // ---------------------------------------------------------------------------------------------------------

        /// <summary>
        /// Loads the project assemblies that are not loaded yet.
        /// </summary>
        /// <returns>
        /// <see langword="false"/> if the main project assembly exists but could not be loaded.
        /// </returns>
        public bool Load(string mainAssemblyPath, string? projectDir, out string? loadedMainAssemblyPath)
        {
            var loadedAssemblies = new List<Assembly>();
            bool success;

            lock (_lock)
            {
                _mainAssemblyPath = Path.GetFullPath(mainAssemblyPath);
                _mainAssemblyName = Path.GetFileNameWithoutExtension(mainAssemblyPath);
                _projectDir = string.IsNullOrEmpty(projectDir) ? null : Path.GetFullPath(projectDir);

                Discover();

                _projects.TryGetValue(_mainAssemblyName, out var main);

                IEnumerable<Project> candidates;

                if (_editorHint)
                {
                    // The editor loads all the projects, including the ones that are not referenced by the main
                    // project (e.g. sub-projects that only contain editor plugins).
                    candidates = _projects.Values.Where(p => p.Discovered);
                }
                else
                {
                    // When running the game, only load the projects that would be exported: the main project and
                    // the sub-projects it depends on.
                    candidates = main != null ? GetProjectsReferencedFromMetadata(main) : Array.Empty<Project>();
                }

                foreach (var project in SortByDependencies(candidates))
                {
                    if (!IsLoadable(project, out var writeTime))
                        continue;

                    var assembly = LoadProject(project, writeTime);
                    if (assembly != null)
                        loadedAssemblies.Add(assembly);
                }

                success = main == null || !main.Discovered || main.IsLoaded;

                loadedMainAssemblyPath = main is { IsLoaded: true } ? main.LoadedAssemblyPath : null;
            }

            // Register the scripts outside the lock, as it may need to resolve assemblies from other threads.
            foreach (var assembly in loadedAssemblies)
            {
                try
                {
                    ScriptManagerBridge.LookupScriptsInAssembly(assembly);
                }
                catch (Exception e)
                {
                    GD.PushError($".NET: Failed to register the scripts of assembly '{assembly.GetName().Name}': {e}");
                }
            }

            return success;
        }

        private IEnumerable<Project> GetProjectsReferencedFromMetadata(Project root)
        {
            var result = new List<Project>();
            var visited = new HashSet<Project>();
            var stack = new Stack<Project>();
            stack.Push(root);

            while (stack.Count > 0)
            {
                var project = stack.Pop();
                if (!project.Discovered || !visited.Add(project))
                    continue;

                result.Add(project);

                foreach (string reference in ReadProjectReferences(project))
                {
                    if (_projects.TryGetValue(reference, out var dependency))
                        stack.Push(dependency);
                }
            }

            return result;
        }

        private IEnumerable<string> ReadProjectReferences(Project project)
        {
            if (!File.Exists(project.AssemblyPath))
                return Array.Empty<string>();

            return ReadAssemblyReferences(project.AssemblyPath)
                .Where(r => !string.Equals(r, project.AssemblyName, StringComparison.OrdinalIgnoreCase) &&
                            _projects.TryGetValue(r, out var p) && p.Discovered)
                .ToArray();
        }

        /// <summary>
        /// Sorts the projects so that dependencies come before the projects that depend on them.
        /// </summary>
        private List<Project> SortByDependencies(IEnumerable<Project> projects)
        {
            var projectSet = new HashSet<Project>(projects);
            var sorted = new List<Project>();
            var state = new Dictionary<Project, bool>(); // false: visiting, true: visited

            var references = projectSet.ToDictionary(p => p, ReadProjectReferences);

            void Visit(Project project)
            {
                if (state.TryGetValue(project, out bool visited))
                {
                    if (!visited)
                    {
                        ReportProblemOnce("cycle:" + project.AssemblyName,
                            $".NET: Circular dependency detected between C# projects involving '{project.AssemblyName}'.");
                    }

                    return;
                }

                state[project] = false;

                foreach (string reference in references[project])
                {
                    if (_projects.TryGetValue(reference, out var dependency) && projectSet.Contains(dependency))
                        Visit(dependency);
                }

                state[project] = true;
                sorted.Add(project);
            }

            foreach (var project in projectSet.OrderBy(p => p.IsMain).ThenBy(p => p.AssemblyName, StringComparer.Ordinal))
                Visit(project);

            return sorted;
        }

        private Assembly? LoadProject(Project project, DateTime writeTime)
        {
            ContextWrapper? context = null;

            try
            {
                project.Dependencies.Clear();
                foreach (string reference in ReadProjectReferences(project))
                    project.Dependencies.Add(reference);

                ContextWrapper? owner = null;
                owner = context = ContextWrapper.Create(project.AssemblyPath, _sharedAssemblies, _mainLoadContext,
                    isCollectible: _editorHint, resolvingHook: name => ResolveFromOtherProjects(project, owner, name));

                project.Context = context;

                var assembly = context.LoadFromAssemblyName(new AssemblyName(project.AssemblyName));

                project.LoadedAssemblyPath = project.AssemblyPath;
                project.LoadedWriteTime = writeTime;
                project.IgnoredWriteTime = null;

                PrintVerbose(project.IsMain ?
                    $".NET: Loaded main C# project assembly '{project.AssemblyName}'." :
                    $".NET: Loaded C# sub-project assembly '{project.AssemblyName}' ('{project.ProjectFilePath}').");

                return assembly;
            }
            catch (Exception e)
            {
                GD.PushError(project.IsMain ?
                    $".NET: Failed to load the main C# project assembly '{project.AssemblyPath}': {e}" :
                    $".NET: Failed to load the assembly of C# sub-project '{project.ProjectFilePath}' ('{project.AssemblyPath}'): {e}");

                project.Context = null;
                project.LoadedAssemblyPath = null;
                project.IgnoredWriteTime = writeTime;

                if (context != null && context.IsCollectible)
                {
                    context.Unload();
                    _unloadingContexts.Add(context);
                }

                return null;
            }
        }

        /// <summary>
        /// Resolves assemblies from the assembly load contexts of other projects. This is what allows projects to
        /// use each other's types: a project referencing another project gets the assembly loaded by that project,
        /// instead of loading its own copy. Third-party assemblies (e.g. NuGet packages) are also shared with the
        /// projects it depends on, when possible.
        /// </summary>
        private Assembly? ResolveFromOtherProjects(Project self, ContextWrapper? selfContext, AssemblyName assemblyName)
        {
            string? name = assemblyName.Name;
            if (name == null || string.Equals(name, self.AssemblyName, StringComparison.OrdinalIgnoreCase))
                return null;

            lock (_lock)
            {
                // The context is no longer the one of the project (it's being unloaded).
                if (selfContext == null || self.Context != selfContext)
                    return null;

                if (_projects.TryGetValue(name, out var other))
                {
                    if (other.Context == null)
                    {
                        // Not loaded (e.g. failed to load). Use our own copy, if we have one.
                        return null;
                    }

                    self.Dependencies.Add(other.AssemblyName);
                    return other.Context.LoadFromAssemblyName(assemblyName);
                }

                foreach (var dependency in EnumerateDependencies(self))
                {
                    var context = dependency.Context;
                    if (context == null)
                        continue;

                    var assembly = context.FindLoadedAssembly(name);
                    if (assembly != null)
                    {
                        if (IsVersionCompatible(assembly.GetName().Version, assemblyName.Version))
                            return assembly;
                        continue;
                    }

                    string? path = context.ResolveAssemblyToPath(assemblyName);
                    if (path != null && IsVersionCompatible(TryGetAssemblyVersion(path), assemblyName.Version))
                        return context.LoadFromAssemblyName(assemblyName);
                }

                return null;
            }

            static bool IsVersionCompatible(Version? available, Version? requested) =>
                requested == null || (available != null && available >= requested);

            static Version? TryGetAssemblyVersion(string path)
            {
                try
                {
                    return System.Reflection.AssemblyName.GetAssemblyName(path).Version;
                }
                catch (Exception)
                {
                    return null;
                }
            }
        }

        /// <summary>
        /// Enumerates the (transitive) dependencies of a project, closest first.
        /// </summary>
        private IEnumerable<Project> EnumerateDependencies(Project project)
        {
            var visited = new HashSet<Project> { project };
            var queue = new Queue<Project>();
            queue.Enqueue(project);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();

                foreach (string dependencyName in current.Dependencies)
                {
                    if (_projects.TryGetValue(dependencyName, out var dependency) && visited.Add(dependency))
                    {
                        yield return dependency;
                        queue.Enqueue(dependency);
                    }
                }
            }
        }

        // ---------------------------------------------------------------------------------------------------------
        // Reloading
        // ---------------------------------------------------------------------------------------------------------

        /// <summary>
        /// Returns <see langword="true"/> if any project assembly changed, or projects were added or removed.
        /// </summary>
        public bool IsReloadNeeded()
        {
            if (!_editorHint)
                return false;

            lock (_lock)
            {
                if (_mainAssemblyPath == null)
                    return false;

                Discover();

                foreach (var project in _projects.Values)
                {
                    if (HasChanged(project) || IsLoadable(project, out _))
                        return true;
                }

                return false;
            }
        }

        /// <summary>
        /// Determines which projects must be reloaded and tells GodotSharp, so that only the scripts,
        /// instances and delegates from those projects are reloaded.
        /// </summary>
        /// <param name="fullReload">Reload all the projects, even if they didn't change.</param>
        /// <param name="isPartial">Whether some loaded projects are going to be kept as is.</param>
        /// <returns><see langword="false"/> if there is nothing to reload.</returns>
        public bool PrepareReload(bool fullReload, out bool isPartial)
        {
            isPartial = false;

            lock (_lock)
            {
                if (_mainAssemblyPath == null)
                    return false;

                Discover();

                var loaded = _projects.Values.Where(p => p.IsLoaded).ToList();
                var toLoad = _projects.Values.Where(p => IsLoadable(p, out _)).ToList();

                var pending = new HashSet<Project>();

                if (fullReload || _forceFullReload)
                {
                    pending.UnionWith(loaded);
                }
                else
                {
                    foreach (var project in loaded)
                    {
                        if (HasChanged(project))
                            pending.Add(project);
                    }

                    // Projects that loaded their own copy of an assembly that is now provided by a project, must be
                    // reloaded to use the assembly from that project instead.
                    foreach (var newProject in toLoad)
                    {
                        foreach (var project in loaded)
                        {
                            if (project.Context!.FindLoadedAssembly(newProject.AssemblyName) != null)
                                pending.Add(project);
                        }
                    }

                    // The projects that depend on the projects being reloaded must be reloaded too.
                    bool added;
                    do
                    {
                        added = false;
                        foreach (var project in loaded)
                        {
                            if (!pending.Contains(project) &&
                                project.Dependencies.Any(d => _projects.TryGetValue(d, out var dependency) &&
                                                              pending.Contains(dependency)))
                            {
                                pending.Add(project);
                                added = true;
                            }
                        }
                    } while (added);
                }

                if (pending.Count == 0 && toLoad.Count == 0)
                {
                    _pendingUnload = null;
                    return false;
                }

                isPartial = pending.Count < loaded.Count;

                if (isPartial && _failedPartialReloads.Contains(GetReloadSetKey(pending)))
                {
                    PrintVerbose($".NET: Reloading [{GetReloadSetKey(pending)}] alone failed before, reloading all the C# projects instead.");
                    pending.UnionWith(loaded);
                    isPartial = false;
                }

                _pendingUnload = pending.ToList();
                _pendingReloadKey = isPartial ? GetReloadSetKey(pending) : null;

                if (isPartial)
                {
                    ScriptManagerBridge.SetAssemblyLoadContextsPendingReload(
                        _pendingUnload.Select(p => p.Context!.GetContext()).OfType<AssemblyLoadContext>());
                }
                else
                {
                    // Every collectible assembly load context.
                    ScriptManagerBridge.SetAssemblyLoadContextsPendingReload(null);
                }

                if (IsVerbose)
                {
                    string Names(IEnumerable<Project> projects) =>
                        string.Join(", ", projects.Select(p => p.AssemblyName).OrderBy(n => n, StringComparer.Ordinal));

                    var kept = loaded.Where(p => !pending.Contains(p)).ToList();
                    GD.Print($".NET: Reloading C# projects. Unloading: [{Names(pending)}]. " +
                             $"Loading: [{Names(pending.Where(p => p.Discovered).Concat(toLoad).Distinct())}]. " +
                             $"Keeping: [{Names(kept)}].");
                }

                return true;
            }
        }

        /// <summary>
        /// Unloads the projects that were determined by <see cref="PrepareReload"/>, or all the projects if it
        /// wasn't called, and waits until their assembly load contexts are collected.
        /// </summary>
        public bool Unload()
        {
            bool wasPartial;
            string? reloadKey;

            lock (_lock)
            {
                var loaded = _projects.Values.Where(p => p.IsLoaded).ToList();
                var pending = _pendingUnload ?? loaded;
                _pendingUnload = null;

                wasPartial = pending.Count < loaded.Count;
                reloadKey = wasPartial ? _pendingReloadKey ?? GetReloadSetKey(pending) : null;
                _pendingReloadKey = null;

                // Release the references to the contexts before unloading them.
                ScriptManagerBridge.SetAssemblyLoadContextsPendingReload(null);

                foreach (var project in pending)
                {
                    var context = project.Context;
                    if (context == null)
                        continue;

                    if (!context.IsCollectible)
                    {
                        Console.Error.WriteLine("Cannot unload a non-collectible assembly load context.");
                        return false;
                    }

                    PrintVerbose($".NET: Unloading assembly load context of C# project '{project.AssemblyName}'...");

                    context.Unload();
                    _unloadingContexts.Add(context);

                    project.Context = null;
                    project.LoadedAssemblyPath = null;
                    project.Dependencies.Clear();
                }

                // Projects that are no longer around.
                foreach (var project in _projects.Values.Where(p => !p.IsLoaded && !p.Discovered).ToList())
                    _projects.Remove(project.AssemblyName);
            }

            // Wait outside the lock, as finalizers or other threads may need to resolve assemblies.
            bool success = WaitForUnloadingContexts(wasPartial);

            lock (_lock)
            {
                if (success)
                {
                    _unloadingContexts.Clear();
                    _forceFullReload = false;
                }
                else if (wasPartial)
                {
                    // Something from the projects that were kept loaded still references the projects that
                    // were unloaded. Reloading every project should solve it.
                    _forceFullReload = true;

                    if (reloadKey != null && _failedPartialReloads.Add(reloadKey))
                    {
                        GD.Print($".NET: The C# projects [{reloadKey.Replace("|", ", ")}] could not be reloaded on their own, " +
                                 "because other loaded C# projects still reference them (for example, through a library " +
                                 "that caches their types). All the C# projects are reloaded instead, now and for the " +
                                 "next changes to these projects.");
                    }
                }
            }

            return success;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool WaitForUnloadingContexts(bool isPartialReload)
        {
            List<ContextWrapper> contexts;

            lock (_lock)
            {
                contexts = _unloadingContexts.ToList();
            }

            if (contexts.Count == 0)
                return true;

            Console.WriteLine("Unloading assembly load context...");

            int startTimeMs = Environment.TickCount;
            bool takingTooLong = false;

            while (contexts.Any(c => c.IsAlive))
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced);
                GC.WaitForPendingFinalizers();

                if (!contexts.Any(c => c.IsAlive))
                    break;

                int elapsedTimeMs = Environment.TickCount - startTimeMs;

                if (!takingTooLong && elapsedTimeMs >= 200 && !isPartialReload)
                {
                    takingTooLong = true;

                    // TODO: How to log from GodotPlugins? (delegate pointer?)
                    Console.Error.WriteLine("Assembly unloading is taking longer than expected...");
                }
                else if (elapsedTimeMs >= (isPartialReload ? PartialReloadUnloadTimeoutMs : FullReloadUnloadTimeoutMs))
                {
                    string alive = string.Join(", ", contexts.Where(c => c.IsAlive).Select(c => c.Name));

                    if (isPartialReload)
                    {
                        // Not an error, a full reload is done next.
                        PrintVerbose($".NET: Assembly load contexts still alive after a partial reload: {alive}.");
                        return false;
                    }

                    // TODO: How to log from GodotPlugins? (delegate pointer?)
                    Console.Error.WriteLine(
                        "Failed to unload assemblies. Possible causes: Strong GC handles, running threads, etc.");
                    Console.Error.WriteLine("Assembly load contexts still alive: " + alive);

                    return false;
                }
            }

            Console.WriteLine("Assembly load context unloaded successfully.");
            return true;
        }

        /// <summary>
        /// Called when giving up on reloading: the current project assemblies are considered up to date,
        /// so no more reloading is attempted until they change again.
        /// </summary>
        public void SkipPendingChanges()
        {
            lock (_lock)
            {
                Discover();

                foreach (var project in _projects.Values)
                {
                    var writeTime = GetWriteTime(project.AssemblyPath);

                    if (writeTime != null)
                        project.IgnoredWriteTime = writeTime;

                    if (project.IsLoaded && !project.Discovered)
                        project.IgnoreRemoval = true;
                }
            }
        }
    }
}
