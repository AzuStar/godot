# Mono / C# Build

- `module_mono_enabled=yes` SCons build does NOT compile C# assemblies. Steps, in order:
  1. `./.venv/bin/python -m SCons platform=linuxbsd target=editor module_mono_enabled=yes -j24`
  2. `bin/godot.linuxbsd.editor.x86_64.mono --headless --generate-mono-glue modules/mono/glue` (writes `GodotSharp/Generated/*.cs` and `GeneratedIncludes.props`; without it MSBuild fails with MSB4019).
  3. `./.venv/bin/python modules/mono/build_scripts/build_assemblies.py --godot-output-dir bin --godot-platform linuxbsd`
- Engine SCons build needs `zstandard` in `.venv` (`./.venv/bin/python -m pip install zstandard`).
- Editor hot reload: `modules/mono/editor/GodotTools/GodotTools/HotReloadAssemblyWatcher.cs` polls every 0.5s and on window focus-in; both go through `TryReloadAssemblies()`, which skips while `BuildManager.IsBuildInProgress` (partially written DLL otherwise).
- C++ side: `CSharpLanguage::is_assembly_reloading_needed()` / `reload_assemblies()` in `modules/mono/csharp_script.cpp`; reload is editor-only.
- EFS refresh after script load: `CSharpScript` calls `EditorFileSystem::update_file` when singleton exists.
- History: reload-time EFS update was reverted and re-added with a deferred call (see git log `modules/mono`); check before changing it.
- C# sub-projects (nested `Godot.NET.Sdk` csproj in `res://`): SDK detects root via `project.godot` (`GodotSubProject`), outputs to `.godot/mono/temp/projects/<Name>/`, writes `godot_subproject.manifest` (Debug only). Editor loads each project assembly in its own ALC (`GodotPlugins/ProjectAssemblyLoader.cs`); partial reload = changed + dependents, filtered via `ScriptManagerBridge.SetAssemblyLoadContextsPendingReload`; C++ retries as full reload when partial unload fails (`CSharpLanguage::_reload_assemblies`). See `modules/mono/README.md`.
- Nested-project exclusion uses `DefaultItemExcludes` with an item transform; `Remove="@(X->'...**')"` globs silently stop working on large item sets (MSBuild exact-match fast path).
- `ManagedCallable::hash()` must stay stable across reloads (object_id + method/type name), else `Signal -= Handler` fails after hot reload.
- Testing: never write to main repo `bin/` (live editor uses `bin/GodotSharp`, and user NuGet cache resolves `Godot.NET.Sdk` from `bin/GodotSharp/Tools/nupkgs`); use isolated HOME/NUGET_PACKAGES/XDG.
- C# GC race (upstream godotengine/godot#83762): a C#-scripted RefCounted held only by its managed object has a weak handle; the GC clears it before the finalizer runs, and a native reference taken in between (`refcount_incremented`, e.g. reload's `rc_instances`) leaves the instance with a released handle. Handled in `csharp_script.cpp` (finalizer recreates/drops, destructor doesn't transfer the pending reference, stale finalizers only unreference, reload skips state). `get_existing_instance_binding` must not create bindings. Logs are prefixed `[GodotNx] C# GC race:`.
