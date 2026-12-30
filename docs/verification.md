# Build and verification

[Back to LocalDesk](../README.md)

The build uses [Build.ps1](../Build.ps1) to compile the Rust helper, restore the locked .NET graph and publish a framework-dependent Windows desktop app. `-SkipRestore` is for a checkout that has already restored its locked packages. If a link step fails with LNK1104 in a deeply nested project, try a short local checkout and a short temporary directory.

## Small offline checks

After building, run from the root of a disposable checkout. These switches use generated content. Substitute `managed` for `native` to exercise the other build. No bare `--self-test` is necessary, since the broader development suite can start a model provider.

~~~powershell
$app = (Resolve-Path .\artifacts\native\LocalDesk.exe).Path
$fixture = Join-Path $env:TEMP ('ld-' + [guid]::NewGuid().ToString('N').Substring(0,8))
New-Item -ItemType Directory -Path $fixture | Out-Null
foreach ($case in 'agent-stall-check','chat-compile-live','test-api-compiler-live','edit-run-checks') {
    $run = Start-Process -FilePath $app -ArgumentList @('--self-test',"--$case") -Wait -PassThru -WindowStyle Hidden
    if ($run.ExitCode -ne 0) { throw "$case failed. Inspect self-test-error.txt beside the executable." }
}
$run = Start-Process -FilePath $app -ArgumentList @('--self-test','--adaptive-check',('"' + $fixture + '"')) -Wait -PassThru -WindowStyle Hidden
if ($run.ExitCode -ne 0) { throw 'Adaptive checks failed' }
~~~

## Release checks

On Windows x64, both the managed and Rust-assisted builds passed these twelve checks. Each run used its own generated fixtures. The commands below identify the test switches, with the extra argument indicated where needed.

| Group | Checks | Scope |
| --- | --- | --- |
| Project safety | `--agent-stall-check`, `--edit-run-checks` | Repeated actions, edits and evidence |
| Project copies | `--zip-check`, `--project-211-check`, `--agent23-check` | Supply a different fresh directory for each. Requires local build tools. The project fixture uses the optional Cline executable and a scripted model. |
| Compiler | `--chat-compile-live`, `--source-role-compiler-live`, `--test-api-compiler-live`, `--numbered-compiler-live` | Synthetic valid and invalid source, snippet selection, references and repairs |
| Routing and tools | `--adaptive-check`, `--pi-check` | Supply separate directories. These use scripted responses. Pi needs its local package and Node.js. |
| Window | `--simple-ui-check` | Pass a fresh directory directly after this switch, without `--self-test`. Checks the layout, menus, restore, project scope and narrow view. |

The three xUnit assemblies restored from NuGet matched the SHA-256 values checked by [TestApiCompilation.cs](../TestApiCompilation.cs) in both variants. The local verification used .NET SDK 9.0.320 and Rust 1.100.1. The checks do not measure model quality, exercise every specialist runtime or validate a live phone connection.
