# Build Versus

Use PowerShell 7 and .NET SDK 10.0.402. From the repository root:

```powershell
git submodule update --init Languages
pwsh -File scripts/build-local.ps1 -Rebuild
```

The helper stages a Release build in `artifacts/local-mod/Multiplayer` and
writes `artifacts/logs/build-local.log`. It leaves the game and profiles alone.
The staged `build-manifest.json` records the game, references, dependency locks,
source revision and assembly hashes. Use `-UpdateLockFile` only when updating dependencies.

The default installation is `C:\GOG Games\RimWorld`. The build reads
`Assembly-CSharp.dll`, `UnityStubs.dll`, `Waylith.dll` and Steamworks from
the game root. Harmony 3 comes from `Mods/2009463077/1.7/Assemblies/0Harmony.dll`.
Override these paths with `-RimWorldDir` and `-HarmonyAssemblyPath` or the
same properties in an ignored `local.props`. RimWorld 1.7 provides Prepatcher
compatibility. Keep game and Harmony DLLs out of the mod.

The helper exports translations from Multiplayer-Locale revision `c5dfc61`
in the initialized submodule, then adds `1.7/Languages` from this repository.
Both clients need the same Versus build (protocol 17010, package `rwmt.Multiplayer`).
Disable any other copy of Multiplayer.

## Headless tests

```powershell
dotnet test Source/Tests -c Release -p:UseLocalGameReferences=true
foreach ($project in Get-ChildItem Tests/*/*.Tests.csproj) {
    dotnet run --project $project.FullName -c Release
    if ($LASTEXITCODE) { throw "$project failed" }
}
```

Run HarmonyCheck separately after building the mod. Use the original game DLLs.
HarmonyCheck grants the mod access to private game members in memory, as RimWorld
does with `WaylithClr.SkipAccessChecks`.

```powershell
$game = 'C:\GOG Games\RimWorld'
$mods = "$env:LOCALAPPDATA\RimWorldVersus\PackageTest\Game\Mods"
dotnet run --project Tests/HarmonyCheck -c Release -- artifacts/local-mod/Multiplayer/1.7 $game $mods
```

The third argument points to the staged mods for compatibility checks.
Omit it to run without those checks.

The tests cover networking, managed fixtures and selected native method bodies.
Joining, saving, reloading and simulation across two game clients still need a live check.

## Desync tracing modes

RNG, world, map, and command synchronization checks remain enabled in every mode.
The normal **Fast** setting records lightweight event context (tick, RNG state and
thing identity), without walking managed call stacks or formatting stack strings.
**None** disables diagnostic event history. **Slow** additionally captures detailed
managed stacks for each eligible event and can significantly increase CPU and memory
usage. Use Slow only when collecting diagnostics for a reproducible issue.

Diagnostic history also requires the session's desync trace logging to be enabled.
The selector is available in the normal mod settings in Release builds, and the
chosen mode is saved. Managed tracing works on ARM64 as well as x64.
