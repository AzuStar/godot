# GodotNx

<p align="center">
  <img src="misc/logo/godotnx/icon.png" width="256" alt="GodotNx logo">
</p>

GodotNx is NOXRAT's custom build of [Godot Engine](https://godotengine.org),
based on Godot 4.8-stable. It focuses on C# workflows.

For everything about Godot itself, see the
[original Godot README](https://github.com/godotengine/godot/blob/master/README.md).

## Version

The version ends in `nx<feature>.<patch>`, for example
`v4.8.stable.mono.nx5.2`. It is set by `build` in [version.py](version.py).

- **New feature:** raise the first number and reset the second to 0
  (`nx5.2` → `nx6.0`).
- **Bug fixed:** raise the second number (`nx5.2` → `nx5.3`).

Each entry below ends with the version that first included it. Numbering started
at `nx4`, which counted a bug fix as a feature, so there is one feature less in
the list than in the version.

## Features

- **C# sub-projects:** a Godot project can contain several `Godot.NET.Sdk`
  projects, for example `res://addons/my_addon/MyAddon.csproj`. Each is built
  into its own assembly, and only changed projects (and the projects that depend
  on them) are hot-reloaded. See
  [modules/mono/README.md](modules/mono/README.md#c-sub-projects). (`nx4`)
- **Safer C# hot reload:** the assembly watcher waits for running builds to
  finish before reloading, and removing a C# signal handler (`-=`) still works
  after an assembly reload. (`nx4`)
- **Linux desktop integration:** every window uses the `GodotNx` app ID / WM
  class, so a desktop entry with `StartupWMClass=GodotNx` matches the editor.
  (`nx4`)
- **Line2D angle lock:** with *Use Angle Lock* enabled in the 2D editor's
  snapping options, dots show where the point being moved or added has to be for
  its segments to be at a multiple of the *Angle Lock Step* (45° by default,
  saved per project): green for the segment from the previous point, red for the
  next one, gold when one position is correct for both. Points are never moved
  to the dots. The dot opacity is in the editor settings, under
  *Editors > Polygon Editor*. (`nx5`)
- **Full version in exports:** export templates must come from the same GodotNx
  version as the editor. They are read from
  `export_templates/4.8.stable.mono.nx<feature>.<patch>`, and official templates
  are no longer offered, because their C# interface is different. Exported
  Android and iOS apps contain the full engine version and commit:
  `org.godotengine.editor.version` in `AndroidManifest.xml` and
  `GodotEngineVersion` in `Info.plist`. How to build the templates:
  [misc/godotnx/README.md](misc/godotnx/README.md). (`nx6.0`)

## Bugs fixed

- **C# GC race:** the editor no longer crashes with `Handle is not initialized`
  when the .NET garbage collector runs during an assembly reload. Affects
  exported games too
  ([godotengine/godot#83762](https://github.com/godotengine/godot/issues/83762)).
  (`nx4`)
- **Deleting a selected node:** the editor no longer crashes when a script
  deletes a node that is selected in the scene tree
  ([godotengine/godot#126918](https://github.com/godotengine/godot/issues/126918)).
  (`nx5.1`)
- **Mobile glow in small viewports:** glow no longer prints errors every frame
  and loses part of its effect in viewports smaller than 64 px, such as
  tooltips. Affects exported games too
  ([godotengine/godot#125072](https://github.com/godotengine/godot/issues/125072)).
  (`nx5.2`)
- **Signal errors after C# hot reload:** property setters that connect a signal
  no longer print `Signal is already connected` on every reload. Methods
  connected in a constructor are no longer called once more after each reload.
  Closing the editor after a failed reload no longer prints `Attempt to
  disconnect a nonexistent connection`. (`nx6.1`)
