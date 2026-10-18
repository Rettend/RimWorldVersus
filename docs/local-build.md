# Local build

This checkout builds **Versus**, including Multiplayer, the equal-start scenario
and the former add-on's bill, rescue and starting-supply rules. These rules live
in `Source/Client/Versus`; the scenario is in `Defs/ScenarioDefs/Versus.xml`.

Run from this checkout with PowerShell 7:

```powershell
git submodule update --init --recursive
pwsh -File scripts/build-local.ps1
```

The script builds only the game client, loader and embedded server/common library.
It stages a complete RimWorld 1.6 mod at
`artifacts/local-mod/Multiplayer`; it does not install, launch or publish anything.
Do not run `workshop_bundler.sh` for this workflow: it also fetches and packages
the older RimWorld 1.5 mod.

Use .NET SDK **10.0.402**, pinned by `global.json`. The game assemblies still
target **net48**, with **C# 12**. The helper finds `dotnet` on PATH or at
`$HOME/.dotnet/dotnet.exe`; override it with `-DotnetPath` if needed.

## Local references

The local build compiles against the installed game, not upstream's older
`Krafs.Rimworld.Ref` reference assemblies. By default it reads
`C:\GOG Games\RimWorld`, using the Harmony and Prepatcher API supplied by
`Mods/2934420800/Assemblies` (Prepatcher). This matches the existing test setup's
Harmony 2.4.2 and Prepatcher API 1.2.0.

Override paths with the script's `-RimWorldDir`, `-HarmonyAssemblyPath` and
`-PrepatcherApiPath` parameters, or create an ignored `local.props`:

```xml
<Project>
  <PropertyGroup>
    <RimWorldDir>D:\Games\RimWorld</RimWorldDir>
    <HarmonyAssemblyPath>D:\Games\RimWorld\Mods\2934420800\Assemblies\0Harmony.dll</HarmonyAssemblyPath>
    <PrepatcherApiPath>D:\Games\RimWorld\Mods\2934420800\Assemblies\0PrepatcherAPI.dll</PrepatcherApiPath>
  </PropertyGroup>
</Project>
```

No game DLLs are copied into source control or the staged mod. Local-reference
overrides apply only when `UseLocalGameReferences=true`, as passed by the helper.
Ordinary upstream build commands retain the original NuGet references.

## Dependency pins

The base commit is `4a3be276bbf90cc597abfa5b299935ca8eeeb285` (Multiplayer 0.11.5,
protocol 54). Common is part of that repository, not a submodule. The API comes
from `RimWorld.MultiplayerAPI` **0.6.0** (source commit
`2840872473baf7654fa05fe7a461ad71dae78722`), not an API submodule. The only
submodule is Languages, pinned to
`8bfffb77a14dbe77c4240fad7291ed2d32dc3572`.

The three `Source/*/packages.lock.json` files pin the restored dependency graph.
Subsequent helper runs restore in locked mode. Use `-UpdateLockFile` only when
intentionally updating those files. `-Rebuild` forces recompilation for a
repeatability check. The staged `build-manifest.json` records source identity,
game version, reference identities and hashes, lock-file hashes and output DLL
hashes.

Use `-Baseline -Rebuild` to compile an isolated copy of the untouched base
commit, even while this checkout has gameplay edits. Its source snapshot and
staged mod stay in `artifacts/baseline-source` and
`artifacts/baseline-mod/Multiplayer`. Each baseline run verifies the snapshot
against the commit's Git blob hashes and refuses modified snapshots. Build logs
are in `artifacts/logs`.

The standalone server and upstream unit tests target net8.0. Building the game
client does not require running them. Microsoft.NETCore.App **8.0.32** is installed
under `$HOME/.dotnet/shared` for tests, alongside .NET 10. The SDK, existing
`dotnet.exe` host and global PATH were not changed.

## Upstream tests

After preparing the baseline with `-Baseline`, run its unmodified test project:

```powershell
& "$HOME/.dotnet/dotnet.exe" test artifacts/baseline-source/Source/Tests/Tests.csproj `
  -c Release -p:UseLocalGameReferences=true `
  --logger 'trx;LogFileName=upstream-baseline.trx' `
  --results-directory artifacts/test-results/upstream
```

The 2026-10-17 run passed **85 tests**, with **0 failed and 0 skipped**. These
cover packets, serialization, replay information, server joining, freezes,
map streaming and time-control fallback. The socket tests use ephemeral loopback
ports, not the running games. Results are in
`artifacts/test-results/upstream/upstream-baseline.trx` and the captured build/test
log is `artifacts/logs/test-upstream.log`.

`TestsOnMono` is a separate native Mono diagnostic executable, not part of that
NUnit suite. It was not run. Passing these tests does not establish gameplay or
Harmony patch compatibility.

## Installation and bridge compatibility

Both test clients must use identical built files. Keep the assembly names
`Multiplayer`, `MultiplayerCommon` and `MultiplayerLoader`, and the package ID
`rwmt.Multiplayer`. Do not enable the original and fork together; renaming the
folder does not change their shared package or assembly identity. Preserve the
RimSort Default profile and existing saves when arranging a separate test install.

The separate `rettend.rimworldversus` add-on must be disabled. From this repository,
`pwsh -File versus/scripts/install.ps1` builds and installs
the complete mod and removes the old add-on from the two Versus test profiles.
It preserves their other settings and backs up the previous installation and
changed profile files. Existing scenario IDs and the saved
`RimWorldVersus.VersusStartingSuppliesPodInfo` type name are retained.

The existing RimBridgeServer Multiplayer companion uses reflection, with no
compile-time Multiplayer reference or MVID/version allowlist. A rebuilt MP MVID
alone does not require rebuilding the companion. Its native type names and
method signatures must remain available. The companion's `assemblyMvid` status
field is diagnostic, not a compatibility check.

### Preserve the installed blueprint target adaptations

The existing local installation is not the official release binary. Its type,
method and field declarations match the staged baseline, including the private
native methods used by the bridge, but two functional Harmony attributes differ.
Before installing a fork for RimWorld **1.6.4871**, carry the installed targets
for both `CanPlaceBlueprintAtPatch` and `CanPlaceBlueprintAtPatch2` in
`Source/Client/Factions/Blueprints.cs`:

```csharp
[HarmonyPatch(typeof(GenConstruct), nameof(GenConstruct.CanPlaceBlueprintAt_NewTemp))]
```

The old `CanPlaceBlueprintAt` method is now only a forwarding wrapper. It lacks
the instructions these transpilers need; the second transpiler's `CodeFinder`
will throw while looking for `IdenticalThingExists`. The `_NewTemp` method
contains the actual implementation. An untouched source baseline can compile
and pass the upstream tests while still having this runtime patching problem.

The remaining inspected method-body differences are equivalent string-range
lowering and compiler-generated record `PrintMembers` code. No additional
behavioral source patch was identified. Binary inspection results are retained
under `artifacts/inspection/binary-comparison.json`.

### Extra chat-contract assembly

The installed `MultiplayerChatCommandContracts.dll` identifies its source as
upstream commit `075ab81bf33397ef19ea85265c5c110a12bd35bb`, the 2026-06-05 chat
command framework change (upstream PR #939, protocol 56). It contains only three
passive attribute classes, with no startup hook or command implementation.

The installed core remains protocol **54**, with the same legacy `joinpoint`,
`kick` and `stop` commands as this baseline. Neither core assembly nor the
loader references or reflectively names the extra contract. A targeted scan of
21 installed MP, bridge, companion and Versus DLLs found no assembly reference
to it. It is not an active newer command framework in this test setup. Keep it
in the full installation backup, but no command-framework port is needed for
this protocol-54 fork. Do not import the protocol-56 framework just to retain
that otherwise inactive file.

### System.Web warning

The unresolved `System.Web` reference comes from RestSharp **106.15.0**, whose
DLL is byte-identical to the existing installation. This is a real optional
dependency: encoded query values, URL-segment decoding and OAuth paths call
`System.Web.HttpUtility`.

MP's two HTTP callers use fixed resources with inline, unencoded query strings
and no URL segments or OAuth. An offline .NET 8 probe successfully constructed
both exact request URLs while explicitly blocking `System.Web`; an encoded-query
control correctly failed on that blocked dependency. This is not an in-game
Mono test, but it confirms that the warning is not a new fork regression and
those current request-building paths do not need the missing assembly. Do not
copy a NuGet framework reference assembly into the mod to silence the warning.

MP and its API use the MIT license; retain their notices. Game reference
assemblies remain Ludeon-owned and must not be redistributed. This workflow
does not publish or push anything.
