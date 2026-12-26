# GodotNx

<p align="center">
  <img src="misc/logo/godotnx/icon.png" width="256" alt="GodotNx logo">
</p>

GodotNx is NOXRAT's custom build of [Godot Engine](https://godotengine.org),
based on Godot 4.8-stable. It focuses on C# workflows.

The version ends in `nxN`, where `N` is the number of addons in the list below,
for example `v4.8.stable.mono.nx5`. It is set by `build` in
[version.py](version.py). Addons on top of upstream:

1. **C# sub-projects:** a Godot project can contain several `Godot.NET.Sdk`
   projects, for example `res://addons/my_addon/MyAddon.csproj`. Each is built
   into its own assembly, and only changed projects (and the projects that
   depend on them) are hot-reloaded. See
   [modules/mono/README.md](modules/mono/README.md#c-sub-projects).
2. **Safer C# hot reload:** the assembly watcher waits for running builds to
   finish before reloading, and removing a C# signal handler (`-=`) still works
   after an assembly reload.
3. **Linux desktop integration:** every window uses the `GodotNx` app ID / WM
   class, so a desktop entry with `StartupWMClass=GodotNx` matches the editor.
4. **C# GC race fix:** the editor no longer crashes with `Handle is not
   initialized` when the .NET garbage collector runs during an assembly reload
   ([godotengine/godot#83762](https://github.com/godotengine/godot/issues/83762)).
5. **Line2D angle lock:** with *Use Angle Lock* enabled in the 2D editor's
   snapping options, dots show where the point being moved or added has to be
   for its segments to be at a multiple of the *Angle Lock Step* (45° by
   default, saved per project): green for the segment from the previous point,
   red for the next one, gold when one position is correct for both. Points are
   never moved to the dots. The dot opacity is in the editor settings, under
   *Editors > Polygon Editor*.

The rest of this file is the upstream Godot Engine README.

## Godot Engine

<p align="center">
  <a href="https://godotengine.org">
    <img src="misc/logo/logo_outlined.svg" width="400" alt="Godot Engine logo">
  </a>
</p>

## 2D and 3D cross-platform game engine

**[Godot Engine](https://godotengine.org) is a feature-packed, cross-platform
game engine to create 2D and 3D games from a unified interface.** It provides a
comprehensive set of [common tools](https://godotengine.org/features), so that
users can focus on making games without having to reinvent the wheel. Games can
be exported with one click to a number of platforms, including the major desktop
platforms (Linux, macOS, Windows), mobile platforms (Android, iOS), as well as
Web-based platforms and [consoles](https://godotengine.org/consoles).

## Free, open source and community-driven

Godot is completely free and open source under the very permissive [MIT license](https://godotengine.org/license).
No strings attached, no royalties, nothing. The users' games are theirs, down
to the last line of engine code. Godot's development is fully independent and
community-driven, empowering users to help shape their engine to match their
expectations. It is supported by the [Godot Foundation](https://godot.foundation/)
not-for-profit.

Before being open sourced in [February 2014](https://github.com/godotengine/godot/commit/0b806ee0fc9097fa7bda7ac0109191c9c5e0a1ac),
Godot had been developed by [Juan Linietsky](https://github.com/reduz) and
[Ariel Manzur](https://github.com/punto-) for several years as an in-house
engine, used to publish several work-for-hire titles.

![Screenshot of a 3D scene in the Godot Engine editor](https://raw.githubusercontent.com/godotengine/godot-design/master/screenshots/editor_tps_demo_1920x1080.jpg)

## Getting the engine

### Binary downloads

Official binaries for the Godot editor and the export templates can be found
[on the Godot website](https://godotengine.org/download).

### Compiling from source

[See the official docs](https://docs.godotengine.org/en/latest/engine_details/development/compiling)
for compilation instructions for every supported platform.

## Community and contributing

Godot is not only an engine but an ever-growing community of users and engine
developers. The main community channels are listed [on the homepage](https://godotengine.org/community).

The best way to get in touch with the core engine developers is to join the
[Godot Contributors Chat](https://chat.godotengine.org).

To get started contributing to the project, see the [contributing guide](CONTRIBUTING.md).
This document also includes guidelines for reporting bugs.

## Documentation and demos

The official documentation is hosted on [Read the Docs](https://docs.godotengine.org).
It is maintained by the Godot community in its own [GitHub repository](https://github.com/godotengine/godot-docs).

The [class reference](https://docs.godotengine.org/en/latest/classes/)
is also accessible from the Godot editor.

We also maintain official demos in their own [GitHub repository](https://github.com/godotengine/godot-demo-projects)
as well as the [Asset Store](https://store.godotengine.org/).

There are also a number of other
[learning resources](https://docs.godotengine.org/en/latest/community/tutorials.html)
provided by the community, such as text and video tutorials, demos, etc.
Consult the [community channels](https://godotengine.org/community)
for more information.

[![Code Triagers Badge](https://www.codetriage.com/godotengine/godot/badges/users.svg)](https://www.codetriage.com/godotengine/godot)
[![Translate on Weblate](https://hosted.weblate.org/widgets/godot-engine/-/godot/svg-badge.svg)](https://hosted.weblate.org/engage/godot-engine/?utm_source=widget)
