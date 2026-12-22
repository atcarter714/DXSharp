# Publishing DXSharp previews

Preview 5 shipped eleven modern SDK package IDs, including the portable FP64 Mathematics package. The SDK release set is defined in `build/release_packages.py`: `DXSharp.Native`, `DXSharp.Mathematics`, `DXSharp.Assets`, `DXSharp.Core`, `DXSharp.DirectML`, `DXSharp.Framework.Desktop`, `DXSharp.Framework`, `DXSharp.Framework.Wpf`, `DXSharp.Framework.WinUI`, `DXSharp.Media` and `DXSharp.Tools.Builds`. Library assets target .NET 10/11 for Windows x64 (Assets and Mathematics are portable; the build tool targets netstandard2.0). Legacy compatibility projects remain independently buildable CI artifacts. Published versions remain immutable.

## One-time configuration

1. In GitHub, create the `nuget` environment and restrict deployments to `main`. Enable a required reviewer if supported by the repository plan. Set the environment secret `NUGET_USER` to the nuget.org profile name of the publishing account.
2. On nuget.org, create a [Trusted Publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing) policy owned by the account or organization that will own the packages. Set repository owner `atcarter714`, repository `DXSharp`, workflow filename `release.yml`, and environment `nuget`. Enable creation and updates for the candidate package IDs above. The first publish requires creation scope. Disable it once all candidate IDs have owners and versions on the feed. For the independent DXSharp.Templates package, define a separate trusted publishing policy scoped to that package, with workflow filename `templates-release.yml` and the same environment.
3. In Azure DevOps, keep `devops/azure-pipelines.yml` configured as the build definition and use build validation on the integration branch. The Azure Release build retains an independently qualified candidate artifact. GitHub Actions holds the public publishing identity. [Azure build and retention](../devops/readme.md)

## Release

1. Prepare the intended `PackageVersion` in `Directory.Build.props` and its matching `doc/releases/<version>.md` notes. Review the [qualification checklist](SDK-Release-Qualification.md) and attach hardware logs to the release review.
2. A merge to `main` that changes a versioned release note starts **DXSharp preview release** automatically. The workflow qualifies the exact triggering commit with Release builds, package consumption, WARP, Windows and Linux NativeAOT, and dedicated DirectStorage/X3DAudio native runtime gates.
3. After qualification, it publishes a GitHub prerelease at that commit and attaches the qualified package set, symbols, and a SHA-256 manifest. The separate NuGet job verifies the downloaded candidate, tag commit, and package version availability, then requests a temporary NuGet credential. It pushes Native, then Core, and then its dependents. The release notes distinguish the GitHub assets from NuGet publication and record the publishing run after successful upload.
4. After upload, the workflow waits for public feed visibility and verifies clean .NET 10/11 consumers using only NuGet.org and new package caches. It restores/builds all 17 runnable samples plus a standalone DXC MSBuild-task consumer, executes the bounded Windows consumer checks, and records public-feed success on the GitHub prerelease. Evidence is retained under `public-nuget-net10` and `public-nuget-net11`. A public-feed failure is not a reason to republish immutable package versions: inspect the logs and rerun only the failed verification job after indexing/network issues are resolved.

For a manual dry run before merging, dispatch the workflow with the exact committed version and **publish** unchecked. A manual publishing run is restricted to `main`. Keep the release tag bound to the manifest's commit.

If the NuGet identity or Trusted Publishing policy is missing, configure it and rerun only the failed NuGet job in the original run. The successful qualification and GitHub release jobs retain the candidate used by the retry. Starting a new full publishing run for an existing release tag is rejected.

A NuGet package version is immutable. If publication fails partway through, keep the failed run's candidate and logs. Check package and symbol status with the owner, confirm the published package contents against that candidate, and upload only missing files from the same artifact. If content differs, choose a new version and requalify. If only the final release-note update failed after a successful NuGet upload, update the existing release to record that upload. The workflow rejects pre-existing package versions to surface partial publication for review.

## Independent template release

`DXSharp.Templates` is published separately. A change to `templates/DXSharp.Templates.csproj` on `main` triggers the template release workflow. Keep the template package version and the generated SDK reference intentional; see [the template guide](../templates/README.md). Do not edit released `doc/releases/*.md` files merely to refresh documentation: they are release triggers, not rolling status pages.

## Azure DevOps access

For a human operator, grant project-scoped access to **Arkaen Engine SDK** and only the repository and pipeline permissions needed for the task. Read access is sufficient for reviewing repositories, runs, and logs. Grant the ability to queue builds or edit pipelines separately as needed. For automation inside Azure Pipelines, use the project's build service identity and scope job authorization to the current project. Keep NuGet publishing tied to the GitHub workflow's Trusted Publishing policy. [Azure pipeline job access tokens](https://learn.microsoft.com/azure/devops/pipelines/process/access-tokens)
