# Contributing to Amon View

You can contribute from a public fork. You do not need write access to this repository.

1. For a bug, open an [issue](https://github.com/JUANES545/amon-view/issues) with your Windows build, Amon View version, and steps to reproduce it. Check screenshots and logs for window titles, file paths, and other private information before attaching them. For security issues, follow the instructions below.
2. Fork the repository, sync your fork with [upstream `develop`](https://github.com/JUANES545/amon-view/tree/develop), and create a branch such as `feature/improve-window-search`. Use `feature/<name>` for fixes and features: one lowercase name with letters, digits, or hyphens, and no username prefix.
3. Open a pull request from your feature branch to `JUANES545/amon-view:develop`. Describe what changed, how to verify it, and any related issue. Keep the change focused and include test coverage for behavior you change.
4. Wait for the Delivery **Validate** check and maintainer review. A maintainer may need to approve workflow runs for a first-time contributor. If you retarget a PR and Delivery does not run, ask a maintainer to review its CI state before merging.

Maintainers promote `develop` from this repository to `main` by pull request. Use a merge commit for that promotion to preserve history. Delivery validates every promotion and only runs the release job with [explicit release approval](installer/BUILDING.txt). Do not target `main` with a contribution.

Build Amon View on Windows x64 with the .NET 10 SDK and Rust 1.88+ (MSVC or GNU with its linker). `dotnet build .\WindowScatter.csproj -c Release` compiles the production crate from `Infrastructure\AmonEngine` offline and embeds its SHA-256 in the WPF assembly. Only this build can be published. Use `-p:AmonReferenceBuild=true` for a non-distributable C# reference build.

From a clean checkout, run `scripts\release\Publish-App.ps1` with `-Version`, the full `-SourceSha` and a new `-OutputDirectory`. Then pass that directory as `-PublishDirectory` to `scripts\release\Build-Package.ps1`, with another new `-OutputDirectory`. The second script builds the machine installer with Inno Setup 6, MSVC x86/x64 build tools and a Windows SDK. It verifies the engine, upgrade inventory and embedded preflight, then writes the compiler inventory beside the release assets. It does not install or upload anything. Rust copyright and license files must be available in the toolchain (`rust-docs`).

## Reporting security issues

Do not post vulnerability details, proof-of-concept code, credentials, or affected user data in public issues, discussions, or pull requests. GitHub private vulnerability reporting is not enabled for Amon View. Ask a maintainer for a private reporting channel before sharing details.
