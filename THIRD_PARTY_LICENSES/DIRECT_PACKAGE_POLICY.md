# Direct package license and support policy

Recorded for the direct package references in every tracked `src` and `tests`
project, starting at review head `399d73aa8a8f0eb9f2a90eee44ad777e16072caf`
and updated for .NET servicing and the shared Commands library. This record
contains 44 direct package/SDK version pairs and supplements, but does not replace,
[`package-inventory.json`](package-inventory.json). The inventory preserves
upstream license, copyright and NOTICE bytes for the audited Windows App and
Commands and CLI graphs; this document additionally covers direct test and build-only
dependencies without claiming that they are redistributed.

## Support decision

- **D11**: Packages released as part of or aligned to .NET 11. Microsoft's
  [.NET support policy](https://dotnet.microsoft.com/platform/support/policy/dotnet-core)
  identifies .NET 11 as Standard Term Support (STS), released November 10,
  2026 and ending support November 14, 2028. Support requires the latest
  servicing patch. The repository pins SDK 11.0.101 and publishes runtime
  11.0.1.
- **W2**: The Windows App SDK 2.x servicing line is current. Microsoft's
  [release channels](https://learn.microsoft.com/windows/apps/windows-app-sdk/release-channels)
  list 2.7.2 as the latest patch and April 29, 2027 as the line's end of
  servicing. The approved corporate NuGet feed now lists 2.7.2. The app
  references only the Foundation, Runtime and WinUI component packages, which
  bring in Base and InteractiveExperiences. `PrunePackageReference` keeps out
  the all-in-one `Microsoft.WindowsAppSDK` package that the Community Toolkit
  asks for, so its AI, machine learning, search and widget files are not shipped.
  Update the prune version together with the component versions.
- **MTOOL**: A Microsoft build, test or command-line package with no separately published
  package-level end-of-support date. Keep an exact version, audit direct and
  transitive advisories, and update as one tested tooling family; this is a
  repository policy, not a Microsoft support promise.
- **UP**: A current stable third-party package with no published fixed
  end-of-support date. Keep an exact version, review release/security activity
  before upgrades, and fail the CI advisory audit. "Current" is not an upstream
  support guarantee.
- **FA**: Fluent Assertions is direct only in tests. Its 8.11.0 package
  contains Xceed's Community License Agreement for non-commercial use.
  Open-source testing falls within that text, but commercial or private
  organizational use requires owner/legal review and may require a paid
  license. It is not a runtime or release-payload dependency.

No license text in this document is substituted for an upstream license.
Existing upstream files remain byte-preserved under `THIRD_PARTY_LICENSES`;
the policy file is first-party documentation and has no upstream hash.

## Direct package record

| Package | Version | License expression / file basis | Support decision |
| --- | --- | --- | --- |
| CommunityToolkit.Mvvm | 8.4.2 | MIT expression | UP |
| CommunityToolkit.WinUI.Controls.SettingsControls | 8.2.250402 | MIT expression | UP |
| coverlet.collector | 10.1.1 | MIT expression | MTOOL; test-only |
| FluentAssertions | 8.11.0 | Xceed Community License file; no SPDX expression | FA; test-only |
| Microsoft.Data.Sqlite | 11.0.1 | MIT expression | D11 |
| Microsoft.Extensions.Caching.Memory | 11.0.1 | MIT expression | D11 |
| Microsoft.Extensions.Configuration.Json | 11.0.1 | MIT expression | D11 |
| Microsoft.Extensions.DependencyInjection | 11.0.1 | MIT expression | D11 |
| Microsoft.Extensions.Hosting | 11.0.1 | MIT expression | D11 |
| Microsoft.Extensions.Http | 11.0.1 | MIT expression | D11 |
| Microsoft.Extensions.Http.Resilience | 11.1.0 | MIT expression | D11 |
| Microsoft.Extensions.Logging | 11.0.1 | MIT expression | D11 |
| Microsoft.Extensions.Logging.Console | 11.0.1 | MIT expression | D11 |
| Microsoft.Extensions.TimeProvider.Testing | 11.0.1 | MIT expression | MTOOL; test-only |
| Microsoft.NET.Test.Sdk | 18.13.0 | MIT expression | MTOOL; test-only |
| Microsoft.Windows.SDK.BuildTools | 10.0.28000.3231 | Microsoft Windows SDK license terms; no SPDX expression | MTOOL; build-only |
| Microsoft.Windows.SDK.BuildTools.WinUIAnalyzer | 0.8.0 | MIT expression | MTOOL; analyzer-only |
| Microsoft.WindowsAppSDK.Foundation | 2.7.2 | Microsoft Software License Terms file; no SPDX expression | W2 |
| Microsoft.WindowsAppSDK.Runtime | 2.7.2 | Microsoft Software License Terms file; no SPDX expression | W2 |
| Microsoft.WindowsAppSDK.WinUI | 2.7.2 | Microsoft Software License Terms file; no SPDX expression | W2 |
| Moq | 4.21.0 | BSD-3-Clause expression | MTOOL; test-only |
| OpenTelemetry | 1.21.0 | Apache-2.0 expression | UP |
| OpenTelemetry.Api | 1.21.0 | Apache-2.0 expression | UP |
| OpenTelemetry.Extensions.Hosting | 1.21.0 | Apache-2.0 expression | UP |
| OpenTelemetry.Instrumentation.Http | 1.21.0 | Apache-2.0 expression | UP |
| OpenTelemetry.Instrumentation.Runtime | 1.21.0 | Apache-2.0 expression | UP |
| Scriban | 7.6.1 | BSD-2-Clause expression | UP |
| Serilog | 4.4.2 | Apache-2.0 expression | UP |
| Serilog.Enrichers.Environment | 3.0.1 | Apache-2.0 expression | UP |
| Serilog.Enrichers.Thread | 4.0.0 | Apache-2.0 expression | UP |
| Serilog.Extensions.Hosting | 11.0.1 | Apache-2.0 expression | UP |
| Serilog.Extensions.Logging | 11.0.1 | Apache-2.0 expression | UP |
| Serilog.Sinks.Console | 6.1.2 | Apache-2.0 expression | UP |
| Serilog.Sinks.Debug | 3.0.1 | Apache-2.0 expression | UP |
| Serilog.Sinks.File | 8.0.0 | Apache-2.0 expression | UP |
| Spectre.Console | 0.57.2 | MIT expression | UP |
| System.CommandLine | 3.0.1 | MIT expression | MTOOL; standalone command-line library |
| System.IO.Hashing | 11.0.1 | MIT expression | D11 |
| System.Security.Cryptography.ProtectedData | 11.0.1 | MIT expression | D11 |
| System.Threading.RateLimiting | 11.0.1 | MIT expression | D11 |
| Uno.Sdk | 7.0.22 | Apache-2.0 expression | UP; MSBuild SDK |
| Velopack | 1.2.161 | MIT expression | UP |
| xunit | 2.9.3 | Apache-2.0 expression | MTOOL; test-only |
| xunit.runner.visualstudio | 4.0.2 | Apache-2.0 expression | MTOOL; test-only |

Package repository, commit, source license metadata and retained file hashes
for the Windows runtime graph remain in `package-inventory.json`. License data
for the additional test-only packages was read from their restored nuspecs.

## Review trigger

Update this record and `package-inventory.json` whenever a direct version or
release payload changes. Do not copy a new upstream notice or license over a
retained file without preserving the source bytes and updating each inventory
SHA-256 value. A payload build must reconcile its actual dependency graph and
license copies; this record alone is not release certification.
