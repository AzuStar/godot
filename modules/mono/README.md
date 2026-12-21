# How to build and run

1. Build Godot with the module enabled: `module_mono_enabled=yes`.
2. After building Godot, use it to generate the C# glue code:
   ```sh
   <godot_binary> --generate-mono-glue ./modules/mono/glue
   ```
3. Build the C# solutions:
   ```sh
   ./modules/mono/build_scripts/build_assemblies.py --godot-output-dir ./bin
   ```

The paths specified in these examples assume the command is being run from
the Godot source root.

# How to deal with NuGet packages

We distribute the API assemblies, our source generators, and our custom
MSBuild project SDK as NuGet packages. This is all transparent to the user,
but it can make things complicated during development.

In order to use Godot with a development of those packages, we must create
a local NuGet source where MSBuild can find them. This can be done with
the .NET CLI:

```sh
dotnet nuget add source ~/MyLocalNugetSource --name MyLocalNugetSource
```

The Godot NuGet packages must be added to that local source. Additionally,
we must make sure there are no other versions of the package in the NuGet
cache, as MSBuild may pick one of those instead.

In order to simplify this process, the `build_assemblies.py` script provides
the following `--push-nupkgs-local` option:

```sh
./modules/mono/build_scripts/build_assemblies.py --godot-output-dir ./bin \
    --push-nupkgs-local ~/MyLocalNugetSource
```

This option ensures the packages will be added to the specified local NuGet
source and that conflicting versions of the package are removed from the
NuGet cache. It's recommended to always use this option when building the
C# solutions during development to avoid mistakes.

# Double Precision Support (REAL_T_IS_DOUBLE)

Follow the above instructions but build Godot with the precision=double argument to scons

When building the NuGet packages, specify `--precision=double` - for example:
```sh
./modules/mono/build_scripts/build_assemblies.py --godot-output-dir ./bin \
    --push-nupkgs-local ~/MyLocalNugetSource --precision=double
```

# C# sub-projects

A Godot project can contain more than one C# project. The C# project at the root
of the Godot project (`res://<assembly_name>.csproj`) is the main project, as
before. Any other C# project inside the Godot project directory that uses
`Godot.NET.Sdk` is a *sub-project*, e.g.:

```xml
<!-- res://addons/my_addon/MyAddon.csproj -->
<Project Sdk="Godot.NET.Sdk/4.8.0">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
</Project>
```

- `Godot.NET.Sdk` finds the Godot project root by looking for `project.godot`
  above the C# project, so script paths (`res://addons/my_addon/...`) and
  build outputs (`res://.godot/mono/temp/projects/<ProjectName>/`) are correct.
- The files of nested C# projects are excluded from the default items of their
  parent projects (set `GodotExcludeNestedProjects` to `false` to disable it).
- Each sub-project has its own references (NuGet packages, other projects...).
  Sub-projects referenced by the main project (`<ProjectReference>`) are part of
  the exported game. Sub-projects that are not referenced by the main project are
  only used in the editor (e.g. editor plugins, inspector plugins).
- The editor builds the main project and every sub-project (through a generated
  `res://.godot/mono/temp/GodotProjects.sln`), adds the sub-projects to the
  solution (for IDEs), and keeps their `Godot.NET.Sdk` version up to date.
- In the editor, each C# project assembly is loaded in its own assembly load
  context. When assemblies change, only the changed projects and the projects
  that depend on them are reloaded. If that's not possible (something in a kept
  project still references the reloaded one, e.g. a shared library caching its
  types), all the projects are reloaded instead, and that set of projects is
  fully reloaded directly from then on.

How it works:

- When building the `Debug` configuration, `Godot.NET.Sdk` writes a manifest for
  each sub-project to `res://.godot/mono/temp/projects/<ProjectName>/godot_subproject.manifest`.
  `GodotPlugins` (`ProjectAssemblyLoader`) uses the manifests to find the
  sub-project assemblies, loads them, and tracks their changes for hot-reloading.
- Assemblies are resolved across load contexts: a project that references another
  project uses the assembly loaded by that project, and third-party assemblies
  are shared with the projects it depends on, so types are the same everywhere.
- For partial reloads, `ScriptManagerBridge.SetAssemblyLoadContextsPendingReload`
  limits the scripts, instances and delegates that the native side serializes
  and reloads to those of the load contexts being unloaded.
- In exported games, the source generators register the scripts of the
  referenced sub-projects (whose assemblies are marked with
  `[assembly: AssemblyMetadata("GodotSubProject", "true")]`).
