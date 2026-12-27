# Build Versus for RimWorld 1.7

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
Both clients need the same Versus build (protocol 17001, package `rwmt.Multiplayer`).
Disable the separate Versus add-on and any other copy of Multiplayer.
For RimWorld 1.6, use `versus/shared-map` and its build instructions.

## Headless tests

```powershell
dotnet test Source/Tests -c Release -p:UseLocalGameReferences=true
foreach ($project in Get-ChildItem Tests/*/*.csproj) {
    dotnet run --project $project.FullName -c Release
    if ($LASTEXITCODE) { throw "$project failed" }
}
```

The tests cover networking, managed fixtures and selected native method bodies.
Joining, saving, reloading and simulation across two game clients still need a live check.
