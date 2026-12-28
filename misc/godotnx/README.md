# Exporting to Android and iOS with GodotNx

An export template is the engine compiled for a phone. The editor packs the game
into it. GodotNx needs its own templates, because its C# interface is different
from the official one.

**Build new templates after every version bump.** The editor only uses templates
of its own version, for example `4.8.stable.mono.nx6.0`.

## Android (Linux)

```sh
misc/godotnx/build_android_templates.sh
```

The script compiles the engine and installs the templates for the editor. It can
run while the editor is open. Options, for example `ARCHS="arm64 x86_64"`, are
listed at the top of the script.

It needs the Android SDK with NDK in `~/Android/Sdk` and JDK 21. If something is
missing, it prints the command that installs it.

### Once per computer

In *Editor Settings > Export > Android*:

- *Android SDK Path*: `/home/<user>/Android/Sdk`
- *Java SDK Path*: `/usr/lib/jvm/java-21-openjdk-amd64`

### Once per game

- *Project Settings > Rendering > Textures > VRAM Compression*: turn on
  *Import ETC2 ASTC*. Godot then imports all textures again.
- *Project > Export*: add an Android preset and set the package name.
- For Google Play, turn on *Gradle Build > Use Gradle Build* and set
  *Export Format* to *AAB*. Google Play does not accept APK files for new apps.
- Create a release key and enter it under *Keystore*. Keep a backup: updates of
  the game must be signed with the same key.

  ```sh
  keytool -genkeypair -v -keystore release.keystore -alias <name> \
      -keyalg RSA -keysize 2048 -validity 10000
  ```

### Crash reports

`android_release_native_symbols.zip`, next to the installed templates, turns the
addresses in a crash report into function names. Keep it for every version that
you release, and upload it to the Play Console with the game (*App bundle
explorer > Downloads > Assets*).

## iOS (Mac)

C# games can only be exported to iOS from a macOS editor, so the Mac needs the
GodotNx editor too. The script builds both the editor and the iOS templates.

1. Install these on the Mac:
   - Xcode 26 or newer. Open it once, so that it installs its components.
   - [.NET 10 SDK](https://dotnet.microsoft.com/download)
2. Clone this repository and the game next to each other, with the same folder
   names as on Linux. The game's `NuGet.Config` refers to `../../godot/bin/`.
   Use the same commit of this repository as on Linux.
3. Run in this repository:

   ```sh
   misc/godotnx/build_ios_on_mac.sh
   ```

4. Open the game with `bin/godot_macos_editor_mono.app`.
5. *Project > Export*: add an iOS preset, then set the *App Store Team ID* and
   the *Bundle Identifier*.
6. Export. Godot creates an Xcode project. Use Xcode to run it on an iPhone or to
   upload it to the App Store.

The templates are for real devices, not for the iOS Simulator.

On iOS the C# code is compiled ahead of time (NativeAOT). Code that creates types
or methods at run time, such as `Reflection.Emit`, does not work there. Read the
`IL2xxx` and `IL3xxx` warnings of the first export.
