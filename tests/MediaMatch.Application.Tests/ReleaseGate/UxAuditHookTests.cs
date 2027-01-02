using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;

namespace MediaMatch.Application.Tests.ReleaseGate;

public sealed class UxAuditHookTests
{
    private static readonly string RepoRoot = FindRepoRoot();
    private static readonly string HookScript = Path.Combine(
        RepoRoot, ".github", "hooks", "scripts", "ux-audit.ps1");
    private static readonly string StaticScript = Path.Combine(
        RepoRoot, ".github", "hooks", "scripts", "ux-audit-static.ps1");

    [Theory]
    [InlineData("Light", null)]
    [InlineData("Dark", null)]
    [InlineData("Light", "MEDIAMATCH_SETTINGS_DIR")]
    [InlineData("Dark", "MEDIAMATCH_LOG_DIR")]
    public void CaptureTheme_DirectLaunch_RequiresChildProfileConfirmationBeforeInspection(
        string theme, string? mismatchedOverride)
    {
        using var repo = GitFixture.Create();
        // Use the app's real path resolver and pre-logging guard without starting WinUI.
        repo.Write("probe/Probe.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <DefineConstants>MEDIAMATCH_UX_CAPTURE</DefineConstants>
              </PropertyGroup>
              <ItemGroup>
                <RuntimeHostConfigurationOption Include="MediaMatch.UxCapture" Value="true" />
                <Compile Include="../../../src/MediaMatch.Core/Paths/MediaMatchPaths.cs" />
                <Compile Include="../../../src/MediaMatch.App/Services/UxCaptureProfile.cs" />
              </ItemGroup>
            </Project>
            """);
        repo.Write("probe/Program.cs", """
            using MediaMatch.App;
            using MediaMatch.Core.Paths;
            if (Environment.GetEnvironmentVariable("PROBE_MISMATCH") is { Length: > 0 } name)
                Environment.SetEnvironmentVariable(name, Path.Combine(Environment.CurrentDirectory, "wrong"));
            var paths = new MediaMatchPaths();
            File.WriteAllLines("observed.txt", [paths.SettingsDirectory, paths.LogDirectory]);
            if (!UxCaptureProfile.Confirm()) return 1;
            Thread.Sleep(30000);
            return 0;
            """);
        var script = repo.Write("capture-contract.ps1", """
            param([string]$CaptureScript, [string]$Theme)
            $ErrorActionPreference = 'Stop'
            $ArtifactDirectory = Join-Path $PWD 'evidence'
            $build = dotnet build probe/Probe.csproj -o 'fixture folder' --verbosity quiet
            if ($LASTEXITCODE) { throw "Probe build failed: $build" }
            $AppPath = if ($IsWindows) { 'fixture folder/Probe.exe' } else { 'fixture folder/Probe' }
            $captures = [Collections.Generic.List[object]]::new()
            $blocked = [Collections.Generic.List[string]]::new()
            $dimensions = [Collections.Generic.List[object]]::new()
            $commands = [Collections.Generic.List[object]]::new()
            $inspectionAttempts = 0
            $homeSelected = $false
            $originalSettings = $env:MEDIAMATCH_SETTINGS_DIR
            $originalLogs = $env:MEDIAMATCH_LOG_DIR
            function Set-RunnerTheme { param([string]$Theme) }
            function Set-UiWindowDimension {
                param([long]$WindowHandle, [string]$Dimension)
                $dimensions.Add([pscustomobject]@{ hwnd = $WindowHandle; dimension = $Dimension })
            }
            function Get-UiWindowDimensionReadiness {
                param($Inspection, [long]$WindowHandle, [string]$Dimension)
                [pscustomobject]@{ ready = $true; detail = "$Dimension is ready" }
            }
            function Invoke-WinApp {
                param([Parameter(Mandatory)][string[]]$Arguments)
                $commands.Add([pscustomobject]@{ arguments = $Arguments })
                if ($Arguments[0] -ne 'ui') { throw "Unexpected launch via WinApp: $Arguments" }
                if ($Arguments[1] -eq 'invoke') {
                    if (($Arguments -join ' ') -ne 'ui invoke MainNavigationHome -w 4242 --action select --json') {
                        throw "Unexpected Home navigation: $Arguments"
                    }
                    $script:homeSelected = $true
                    '{}'
                } elseif ($Arguments[1] -eq 'inspect') {
                    $script:inspectionAttempts++
                    if ($homeSelected) {
                        $homeItem = if ($dimensions.Count -gt 0 -and $dimensions[-1].dimension -eq 'minimum') {
                            '    { "automationId": "PART_PaneToggleButton", "isOffscreen": false, "isEnabled": true, "width": 40, "height": 28 },'
                        } else {
                            '    { "automationId": "MainNavigationHome", "isOffscreen": false, "isEnabled": true, "width": 40, "height": 36 },'
                        }
                        '{'; '  "windows": ['
                        '    { "hwnd": 1111, "elements": [{ "automationId": "UnrelatedDialog", "isOffscreen": false, "width": 100, "height": 100 }] },'
                        '    { "hwnd": 4242, "elements": ['
                        $homeItem
                        '    { "automationId": "NavFrame", "isOffscreen": false, "isEnabled": true, "width": 504, "height": 554, "children": ['
                        '      { "name": "File Matching", "isOffscreen": false, "isEnabled": true, "width": 504, "height": 554, "children": ['
                        '        { "automationId": "FileMatchingCommandBar", "isOffscreen": false, "isEnabled": true, "width": 480, "height": 48 }'
                        '      ] }'
                        '    ] }'
                        '  ] }]'; '}'
                    } elseif ($inspectionAttempts -eq 1) {
                        '{'; '  "windows": ['
                        '    { "hwnd": 1111, "elements": [{ "automationId": "SplashOverlay", "isOffscreen": false, "width": 800, "height": 600 }] },'
                        '    { "hwnd": 4242, "elements": ['
                        '    { "automationId": "MainNavigationHome", "isOffscreen": false, "isEnabled": true, "width": 40, "height": 36 }'
                        '  ] }]'; '}'
                    } elseif ($inspectionAttempts -eq 2) {
                        '{'; '  "windows": ['
                        '    { "hwnd": 1111, "elements": [{ "automationId": "SplashOverlay", "isOffscreen": false, "width": 800, "height": 600 }] },'
                        '    { "hwnd": 4242, "elements": ['
                        '    { "automationId": "SplashOverlay", "isOffscreen": false, "width": 800, "height": 600 },'
                        '    { "automationId": "MainNavigationHome", "isOffscreen": false, "isEnabled": true, "width": 40, "height": 36 }'
                        '  ] }]'; '}'
                    } else {
                        '{'; '  "windows": ['
                        '    { "hwnd": 1111, "elements": [{ "automationId": "UnrelatedDialog", "isOffscreen": false, "width": 100, "height": 100 }] },'
                        '    { "hwnd": 4242, "elements": ['
                        '    { "automationId": "MainNavigationHome", "isOffscreen": false, "isEnabled": true, "width": 40, "height": 36 },'
                        '    { "automationId": "NavFrame", "isOffscreen": false, "isEnabled": true, "width": 504, "height": 554, "children": ['
                        '      { "name": "Settings", "isOffscreen": false, "isEnabled": true, "width": 504, "height": 554 }'
                        '    ] }'
                        '  ] }]'; '}'
                    }
                } elseif ($Arguments[1] -eq 'screenshot') {
                    if (-not $homeSelected) { throw 'Screenshot attempted before the Home page was loaded.' }
                    $expectedScreenshot = "ui screenshot -w 4242 --output $($Arguments[5]) --capture-screen --json"
                    if (($Arguments -join ' ') -ne $expectedScreenshot) {
                        throw "Screenshot must target the validated MediaMatch HWND: $Arguments"
                    }
                    [IO.File]::WriteAllBytes($Arguments[5], [byte[]]@(1, 2, 3))
                    '{}'
                } else {
                    throw "Unexpected command: $Arguments"
                }
            }
            $ast = [Management.Automation.Language.Parser]::ParseFile($CaptureScript, [ref]$null, [ref]$null)
            foreach ($name in @(
                'Get-UxOptionalProperty',
                'Get-UiAutomationElements',
                'Test-UiElementUsable',
                'Test-HomePageContentReady',
                'Get-CaptureReadiness',
                'Get-MediaMatchWindowHandle'
            )) {
                $definition = $ast.Find({
                    param($node)
                    $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
                }, $true)
                . ([scriptblock]::Create($definition.Extent.Text))
            }
            $capture = $ast.Find({
                param($node)
                $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Capture-Theme'
            }, $true)
            . ([scriptblock]::Create($capture.Extent.Text))
            Capture-Theme -Theme $Theme
            if ($env:MEDIAMATCH_SETTINGS_DIR -ne $originalSettings -or $env:MEDIAMATCH_LOG_DIR -ne $originalLogs) {
                throw 'Capture leaked its profile into the calling process.'
            }
            if ($captures[0].processId -gt 0 -and (Get-Process -Id $captures[0].processId -ErrorAction SilentlyContinue)) {
                throw 'Capture leaked the child process.'
            }
            @{
                captures = @($captures)
                commands = @($commands)
                dimensions = @($dimensions)
            } |
                ConvertTo-Json -Depth 8
            """);
        var captureScript = Path.Combine(RepoRoot, ".github", "hooks", "scripts", "ux-audit-ci-capture.ps1");

        var process = RunPowerShell(script, ["-CaptureScript", captureScript, "-Theme", theme], null, repo.Root,
            new Dictionary<string, string>
            {
                ["MEDIAMATCH_SETTINGS_DIR"] = Path.Combine(repo.Root, "parent-settings"),
                ["MEDIAMATCH_LOG_DIR"] = Path.Combine(repo.Root, "parent-logs"),
                ["PROBE_MISMATCH"] = mismatchedOverride ?? string.Empty
            });

        process.ExitCode.Should().Be(0, process.Stderr);
        using var result = JsonDocument.Parse(process.Stdout);
        var captures = result.RootElement.GetProperty("captures").EnumerateArray().ToArray();
        var processExited = mismatchedOverride is not null;
        captures.Should().HaveCount(processExited ? 1 : 3);
        var capture = captures[0];
        capture.GetProperty("status").GetString().Should().Be(processExited ? "BLOCKED" : "CAPTURED", process.Stdout);
        capture.GetProperty("theme").GetString().Should().Be(theme);
        var childId = capture.GetProperty("processId").GetInt32();
        childId.Should().BePositive();
        var profileRoot = Directory.GetDirectories(Path.Combine(repo.Root, "ux-profiles")).Single();
        var observed = File.ReadAllLines(Path.Combine(profileRoot, "observed.txt"));
        observed.Should().Equal(
            Path.Combine(profileRoot, mismatchedOverride == "MEDIAMATCH_SETTINGS_DIR" ? "wrong" : "settings"),
            Path.Combine(profileRoot, mismatchedOverride == "MEDIAMATCH_LOG_DIR" ? "wrong" : "logs"));
        if (processExited)
        {
            capture.GetProperty("detail").GetString().Should().Contain("exited before confirming profile isolation");
            result.RootElement.GetProperty("commands").GetArrayLength().Should().Be(0);
            return;
        }
        captures.Select(entry => entry.GetProperty("dimension").GetString()).Should()
            .Equal("default", "minimum", "maximized");
        var resizedWindows = result.RootElement.GetProperty("dimensions").EnumerateArray().ToArray();
        resizedWindows.Select(entry => entry.GetProperty("dimension").GetString()).Should()
            .Equal("minimum", "maximized");
        resizedWindows.Should().OnlyContain(entry =>
            entry.GetProperty("hwnd").GetInt64() == 4242,
            "the HWND must belong to the ready window containing MainNavigationHome, not windows[0]");
        result.RootElement.GetProperty("commands").GetArrayLength().Should().Be(10);
        var invokeCommands = result.RootElement.GetProperty("commands").EnumerateArray()
            .Where(command => command.GetProperty("arguments")[1].GetString() == "invoke")
            .ToArray();
        invokeCommands.Should().ContainSingle(
            "an alternate startup state must be replaced by deliberately selecting Rename while its item is visible");
        var inspectCommands = result.RootElement.GetProperty("commands").EnumerateArray()
            .Where(command => command.GetProperty("arguments").GetArrayLength() > 1 &&
                command.GetProperty("arguments")[1].GetString() == "inspect")
            .Select(command => command.GetProperty("arguments").EnumerateArray()
                .Select(argument => argument.GetString()).ToArray())
            .ToArray();
        inspectCommands.Should().HaveCount(6);
        var expectedInspectArguments = new[]
        {
            "ui", "inspect", "-a", childId.ToString(), "--depth", "8", "--json"
        };
        inspectCommands.Should().OnlyContain(arguments =>
            arguments.SequenceEqual(expectedInspectArguments),
            "the readiness query must inspect the full non-interactive UIA tree through SplashOverlay");
        using var launch = JsonDocument.Parse(File.ReadAllText(Path.Combine(repo.Root, "evidence", theme, "launch.json")));
        launch.RootElement.GetProperty("ProcessId").GetInt32().Should().Be(childId);
        launch.RootElement.GetProperty("profileConfirmed").GetBoolean().Should().BeTrue();
        using var inspection = JsonDocument.Parse(File.ReadAllText(capture.GetProperty("inspect").GetString()!));
        var inspectedElements = inspection.RootElement.GetProperty("windows")[1]
            .GetProperty("elements").EnumerateArray().ToArray();
        inspectedElements.Should().ContainSingle(element =>
            element.GetProperty("automationId").GetString() == "MainNavigationHome");
        inspectedElements.Should().NotContain(element =>
            element.GetProperty("automationId").GetString() == "SplashOverlay");
        inspectedElements.Should().Contain(element =>
            element.GetProperty("automationId").GetString() == "NavFrame" &&
            element.GetProperty("children")[0].GetProperty("name").GetString() == "File Matching");
        using var minimumInspection = JsonDocument.Parse(File.ReadAllText(
            captures[1].GetProperty("inspect").GetString()!));
        minimumInspection.RootElement.GetProperty("windows")[1].GetProperty("elements").EnumerateArray()
            .Select(element => element.GetProperty("automationId").GetString())
            .Should().NotContain("MainNavigationHome",
                "the collapsed Minimal pane hides the Home item; Home content alone proves minimum readiness");
    }

    [Theory]
    [InlineData("ux-audit.yml", "")]
    [InlineData("ux-designer-review.yml", "pr_under_test/")]
    public void Workflow_Capture_UsesMatchingUnpackagedBuildAndGuard(string fileName, string prefix)
    {
        var workflow = File.ReadAllText(Path.Combine(RepoRoot, ".github", "workflows", fileName));
        workflow.Should().Contain($"dotnet restore {prefix}src/MediaMatch.App/MediaMatch.App.csproj -p:MediaMatchUxCapture=true");
        workflow.Should().Contain($"-p:MediaMatchUxCapture=true -p:Platform=x64 -r win-x64 -o {prefix}artifacts/ux-app");
        workflow.Should().Contain($"-AppPath {prefix}artifacts/ux-app/MediaMatch.App.exe");
        if (prefix.Length > 0)
        {
            workflow.Should().Contain("$capture = '_trusted_gate/.github/hooks/scripts/ux-audit-ci-capture.ps1'");
            workflow.Should().Contain("if ($actual -ne $env:EXPECTED_CAPTURE_HASH)");
        }
        var program = File.ReadAllText(Path.Combine(RepoRoot, "src", "MediaMatch.App", "Program.cs"));
        program.IndexOf("if (!UxCaptureProfile.Confirm())", StringComparison.Ordinal)
            .Should().BeInRange(0, program.IndexOf("VelopackApp.Build()", StringComparison.Ordinal) - 1);
    }

    [Fact]
    public void CaptureDimensionReadiness_MinimumUsesDpiAdjustedProductBounds()
    {
        var script = """
            param([string]$CaptureScript)
            $ErrorActionPreference = 'Stop'
            $ast = [Management.Automation.Language.Parser]::ParseFile($CaptureScript, [ref]$null, [ref]$null)
            $optionalProperty = $ast.Find({
                param($node)
                $node -is [Management.Automation.Language.FunctionDefinitionAst] -and
                    $node.Name -eq 'Get-UxOptionalProperty'
            }, $true)
            . ([scriptblock]::Create($optionalProperty.Extent.Text))
            $definition = $ast.Find({
                param($node)
                $node -is [Management.Automation.Language.FunctionDefinitionAst] -and
                    $node.Name -eq 'Get-UiWindowDimensionReadiness'
            }, $true)
            . ([scriptblock]::Create($definition.Extent.Text))
            $inspection = @'
            {
              "windows": [{
                "hwnd": 4242,
                "windowDpi": 192,
                "elements": [{ "type": "Window", "width": 1040, "height": 1280 }]
              }]
            }
            '@ | ConvertFrom-Json
            Get-UiWindowDimensionReadiness `
                -Inspection $inspection -WindowHandle 4242 -Dimension minimum |
                ConvertTo-Json -Depth 4
            """;
        var captureScript = Path.Combine(RepoRoot, ".github", "hooks", "scripts", "ux-audit-ci-capture.ps1");
        using var repo = GitFixture.Create();

        var process = RunPowerShell(
            repo.Write("minimum-dimension-contract.ps1", script),
            ["-CaptureScript", captureScript],
            null,
            repo.Root);

        process.ExitCode.Should().Be(0, process.Stderr);
        using var result = JsonDocument.Parse(process.Stdout);
        result.RootElement.GetProperty("ready").GetBoolean().Should().BeTrue();
        result.RootElement.GetProperty("detail").GetString().Should().Contain("1040x1280");
    }

    [Fact]
    public void CaptureReadiness_MissingOptionalUiaProperties_FailsReadinessWithoutStrictModeException()
    {
        var script = """
            param([string]$CaptureScript)
            $ErrorActionPreference = 'Stop'
            $ast = [Management.Automation.Language.Parser]::ParseFile($CaptureScript, [ref]$null, [ref]$null)
            foreach ($name in @(
                'Get-UxOptionalProperty',
                'Get-UiAutomationElements',
                'Test-UiElementUsable',
                'Test-HomePageContentReady',
                'Get-CaptureReadiness',
                'Get-UiWindowDimensionReadiness'
            )) {
                $definition = $ast.Find({
                    param($node)
                    $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
                }, $true)
                . ([scriptblock]::Create($definition.Extent.Text))
            }
            Set-StrictMode -Version Latest
            $inspection = @'
            {
              "windows": [{
                "hwnd": 4242,
                "elements": [
                  { "automationId": "SplashOverlay", "isOffscreen": true },
                  { "automationId": "MainNavigationHome" }
                ]
              }]
            }
            '@ | ConvertFrom-Json
            @{
                capture = Get-CaptureReadiness -Inspection $inspection -SplashWasObserved $true
                dimension = Get-UiWindowDimensionReadiness `
                    -Inspection $inspection -WindowHandle 4242 -Dimension minimum
            } | ConvertTo-Json -Depth 6
            """;
        var captureScript = Path.Combine(RepoRoot, ".github", "hooks", "scripts", "ux-audit-ci-capture.ps1");
        using var repo = GitFixture.Create();

        var process = RunPowerShell(
            repo.Write("optional-uia-properties.ps1", script),
            ["-CaptureScript", captureScript],
            null,
            repo.Root);

        process.ExitCode.Should().Be(0, process.Stderr);
        using var result = JsonDocument.Parse(process.Stdout);
        result.RootElement.GetProperty("capture").GetProperty("ready").GetBoolean().Should().BeFalse();
        result.RootElement.GetProperty("dimension").GetProperty("ready").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public void CaptureResult_AllDimensionsCapturedAndStaticSignedOff_RemainsBlockedFromSignOff()
    {
        var script = """
            param([string]$CaptureScript)
            $ErrorActionPreference = 'Stop'
            $ast = [Management.Automation.Language.Parser]::ParseFile($CaptureScript, [ref]$null, [ref]$null)
            foreach ($name in @(
                'Get-CapturedDimensions',
                'Get-UnverifiedDimensions',
                'Get-UxCaptureVerdict',
                'Exit-UxCaptureVerdict'
            )) {
                $definition = $ast.Find({
                    param($node)
                    $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
                }, $true)
                . ([scriptblock]::Create($definition.Extent.Text))
            }
            $captures = @(
                foreach ($theme in @('Light', 'Dark')) {
                    foreach ($dimension in @('default', 'minimum', 'maximized')) {
                        [pscustomobject]@{
                            theme = $theme
                            dimension = $dimension
                            status = 'CAPTURED'
                        }
                    }
                }
            )
            $verdict = Get-UxCaptureVerdict `
                -StaticVerdict 'SIGNED_OFF' `
                -BlockedChecks @()
            [ordered]@{
                capturedDimensions = @(Get-CapturedDimensions -Captures $captures)
                unverifiedDimensions = @(Get-UnverifiedDimensions -Captures $captures)
                verdict = $verdict
            } | ConvertTo-Json -Depth 4
            Exit-UxCaptureVerdict -Verdict $verdict
            """;
        var captureScript = Path.Combine(RepoRoot, ".github", "hooks", "scripts", "ux-audit-ci-capture.ps1");
        using var repo = GitFixture.Create();

        var process = RunPowerShell(
            repo.Write("capture-verdict-contract.ps1", script),
            ["-CaptureScript", captureScript],
            null,
            repo.Root);

        process.ExitCode.Should().Be(1, process.Stderr);
        using var result = JsonDocument.Parse(process.Stdout);
        result.RootElement.GetProperty("capturedDimensions").EnumerateArray()
            .Select(dimension => dimension.GetString()).Should()
            .Equal("default", "minimum", "maximized");
        result.RootElement.GetProperty("unverifiedDimensions").GetArrayLength().Should().Be(0);
        result.RootElement.GetProperty("verdict").GetString().Should().Be("NOT_SIGNED_OFF");
    }

    [Fact]
    public void CaptureReadiness_RequiresSplashObservationBeforeReadyingHome()
    {
        using var repo = GitFixture.Create();
        var script = repo.Write("readiness-contract.ps1", """
            param([string]$CaptureScript)
            $ErrorActionPreference = 'Stop'
            $ast = [Management.Automation.Language.Parser]::ParseFile($CaptureScript, [ref]$null, [ref]$null)
            foreach ($name in @(
                'Get-UxOptionalProperty',
                'Get-UiAutomationElements',
                'Test-UiElementUsable',
                'Test-HomePageContentReady',
                'Get-CaptureReadiness'
            )) {
                $definition = $ast.Find({
                    param($node)
                    $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
                }, $true)
                . ([scriptblock]::Create($definition.Extent.Text))
            }
            $covered = @'
            {
              "windows": [{
                "elements": [
                  { "automationId": "SplashOverlay", "isOffscreen": false, "width": 800, "height": 600 },
                  { "automationId": "MainNavigationHome", "isOffscreen": false, "isEnabled": true, "width": 40, "height": 36 }
                ]
              }]
            }
            '@ | ConvertFrom-Json
            $hidden = @'
            {
              "windows": [{
                "elements": [
                  { "automationId": "SplashOverlay", "isOffscreen": true, "width": 800, "height": 600 },
                  { "automationId": "MainNavigationHome", "isOffscreen": false, "isEnabled": true, "width": 40, "height": 36 }
                ]
              }]
            }
            '@ | ConvertFrom-Json
            $ready = @'
            {
              "windows": [{
                "elements": [
                  { "automationId": "MainNavigationHome", "isOffscreen": false, "isEnabled": true, "width": 40, "height": 36 }
                ]
              }]
            }
            '@ | ConvertFrom-Json
            [ordered]@{
              absentBeforeObservation = Get-CaptureReadiness -Inspection $ready
              covered = Get-CaptureReadiness -Inspection $covered
              hiddenOnFirstObservation = Get-CaptureReadiness -Inspection $hidden
              readyAfterObservation = Get-CaptureReadiness -Inspection $ready -SplashWasObserved $true
            } | ConvertTo-Json -Depth 8
            """);
        var captureScript = Path.Combine(RepoRoot, ".github", "hooks", "scripts", "ux-audit-ci-capture.ps1");

        var process = RunPowerShell(script, ["-CaptureScript", captureScript], null, repo.Root);

        process.ExitCode.Should().Be(0, process.Stderr);
        using var result = JsonDocument.Parse(process.Stdout);
        var absentBeforeObservation = result.RootElement.GetProperty("absentBeforeObservation");
        absentBeforeObservation.GetProperty("ready").GetBoolean().Should().BeFalse();
        absentBeforeObservation.GetProperty("splashObserved").GetBoolean().Should().BeFalse();
        absentBeforeObservation.GetProperty("detail").GetString().Should().Contain("has not been observed");
        var covered = result.RootElement.GetProperty("covered");
        covered.GetProperty("ready").GetBoolean().Should().BeFalse();
        covered.GetProperty("detail").GetString().Should().Contain("SplashOverlay");
        covered.GetProperty("splashObserved").GetBoolean().Should().BeTrue();
        var hiddenOnFirstObservation = result.RootElement.GetProperty("hiddenOnFirstObservation");
        hiddenOnFirstObservation.GetProperty("ready").GetBoolean().Should().BeTrue();
        hiddenOnFirstObservation.GetProperty("splashObserved").GetBoolean().Should().BeTrue();
        var readyAfterObservation = result.RootElement.GetProperty("readyAfterObservation");
        readyAfterObservation.GetProperty("ready").GetBoolean().Should().BeTrue();
        readyAfterObservation.GetProperty("detail").GetString().Should().Contain("Home landmark");
    }

    [Fact]
    public void CaptureReadiness_MinimumRequiresLoadedHomePageNotNavigationChrome()
    {
        using var repo = GitFixture.Create();
        var script = repo.Write("home-content-contract.ps1", """
            param([string]$CaptureScript)
            $ErrorActionPreference = 'Stop'
            $ast = [Management.Automation.Language.Parser]::ParseFile($CaptureScript, [ref]$null, [ref]$null)
            foreach ($name in @(
                'Get-UxOptionalProperty',
                'Get-UiAutomationElements',
                'Test-UiElementUsable',
                'Test-HomePageContentReady',
                'Get-CaptureReadiness'
            )) {
                $definition = $ast.Find({
                    param($node)
                    $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
                }, $true)
                . ([scriptblock]::Create($definition.Extent.Text))
            }
            function New-Shell([string]$PageName, [bool]$CommandBarOffscreen) {
                @"
            {
              "windows": [{
                "elements": [
                  { "automationId": "PART_PaneToggleButton", "isOffscreen": false, "isEnabled": true, "width": 40, "height": 28 },
                  { "automationId": "NavView", "isOffscreen": false, "isEnabled": true, "width": 504, "height": 555, "children": [
                    { "automationId": "NavFrame", "isOffscreen": false, "isEnabled": true, "width": 504, "height": 554, "children": [
                      { "name": "$PageName", "isOffscreen": false, "isEnabled": true, "width": 504, "height": 554, "children": [
                        { "automationId": "HomePageScrollViewer", "isOffscreen": false, "isEnabled": true, "width": 504, "height": 554, "children": [
                          { "automationId": "FileMatchingCommandBar", "isOffscreen": $($CommandBarOffscreen.ToString().ToLowerInvariant()), "isEnabled": true, "width": 480, "height": 48 }
                        ] }
                      ] }
                    ] }
                  ] }
                ]
              }]
            }
            "@ | ConvertFrom-Json
            }
            [ordered]@{
              firstRunSettings = Get-CaptureReadiness -Inspection (New-Shell 'Settings' $false) `
                -SplashWasObserved $true -RequireHomeNavigation $false -RequireHomeContent $true
              homeCommandsOffscreen = Get-CaptureReadiness -Inspection (New-Shell 'File Matching' $true) `
                -SplashWasObserved $true -RequireHomeNavigation $false -RequireHomeContent $true
              homeAtMinimum = Get-CaptureReadiness -Inspection (New-Shell 'File Matching' $false) `
                -SplashWasObserved $true -RequireHomeNavigation $false -RequireHomeContent $true
              homeWithoutNavigationAtDefault = Get-CaptureReadiness -Inspection (New-Shell 'File Matching' $false) `
                -SplashWasObserved $true -RequireHomeNavigation $true -RequireHomeContent $true
            } | ConvertTo-Json -Depth 8
            """);
        var captureScript = Path.Combine(RepoRoot, ".github", "hooks", "scripts", "ux-audit-ci-capture.ps1");

        var process = RunPowerShell(script, ["-CaptureScript", captureScript], null, repo.Root);

        process.ExitCode.Should().Be(0, process.Stderr);
        using var result = JsonDocument.Parse(process.Stdout);
        var firstRunSettings = result.RootElement.GetProperty("firstRunSettings");
        firstRunSettings.GetProperty("ready").GetBoolean().Should().BeFalse(
            "a usable pane toggle over an alternate startup state is not a loaded Rename screen");
        firstRunSettings.GetProperty("detail").GetString().Should().Contain("Home page");
        result.RootElement.GetProperty("homeCommandsOffscreen").GetProperty("ready").GetBoolean()
            .Should().BeFalse();
        var homeAtMinimum = result.RootElement.GetProperty("homeAtMinimum");
        homeAtMinimum.GetProperty("ready").GetBoolean().Should().BeTrue(process.Stdout);
        homeAtMinimum.GetProperty("homeNavigationReady").GetBoolean().Should().BeFalse();
        homeAtMinimum.GetProperty("homeContentReady").GetBoolean().Should().BeTrue();
        result.RootElement.GetProperty("homeWithoutNavigationAtDefault").GetProperty("ready").GetBoolean()
            .Should().BeFalse("default and maximized captures still require the visible Home navigation item");
    }

    [Fact]
    public void CaptureReadiness_SplashOverlay_IsObservableByAutomation()
    {
        var mainWindow = File.ReadAllText(Path.Combine(
            RepoRoot, "src", "MediaMatch.App", "MainWindow.xaml"));

        mainWindow.Should().MatchRegex(
            @"(?s)<Grid\s+x:Name=""SplashOverlay"".*AutomationProperties\.AutomationId=""SplashOverlay""");
    }

    [Theory]
    [InlineData("edit-object")]
    [InlineData("edit-string")]
    [InlineData("create-object")]
    [InlineData("apply-patch")]
    public void PostToolUse_UiEdit_DetectsExpectedPath(string shape)
    {
        using var repo = GitFixture.Create();
        repo.Write("Page.xaml", Xaml("<TextBlock Text=\"Hello\" />"));
        repo.Commit("baseline");
        Hook(repo, "sessionStart", Payload(repo, "session", null, null));

        var payload = shape switch
        {
            "edit-object" => Payload(repo, "session", "edit",
                """{"path":"Page.xaml","oldText":"","newText":""}""", isObjectArgs: true),
            "edit-string" => Payload(repo, "session", "edit",
                """{"path":"Page.xaml","oldText":"","newText":""}"""),
            "create-object" => Payload(repo, "session", "create",
                """{"path":"Page.xaml","content":"<Page />"}""", isObjectArgs: true),
            "apply-patch" => Payload(repo, "session", "apply_patch",
                """{"patch":"*** Begin Patch\n*** Update File: Page.xaml\n@@\n-<A />\n+<B />\n*** End Patch"}""",
                isObjectArgs: true),
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };
        Hook(repo, "postToolUse", payload);

        repo.ReadState("session").RootElement.GetProperty("recordedFiles")
            .EnumerateArray().Should().ContainSingle(x => x.GetString() == "Page.xaml");
    }

    [Fact]
    public void PostToolUse_NonXaml_DoesNotRecordFile()
    {
        using var repo = GitFixture.Create();
        repo.Write("Readme.cs", "class Readme {}");
        repo.Commit("baseline");
        Hook(repo, "sessionStart", Payload(repo, "session", null, null));

        Hook(repo, "postToolUse", Payload(repo, "session", "edit",
            """{"path":"Readme.cs"}""", isObjectArgs: true));

        repo.ReadState("session").RootElement.GetProperty("recordedFiles").GetArrayLength().Should().Be(0);
    }

    [Theory]
    [InlineData("view")]
    [InlineData("grep")]
    public void PostToolUse_ReadOnlyTool_DoesNotRecordOrReportPath(string toolName)
    {
        using var repo = GitFixture.Create();
        repo.Write("Page.xaml", Xaml("<TextBlock Foreground=\"#fff\" />"));
        repo.Commit("baseline");
        Hook(repo, "sessionStart", Payload(repo, "session", null, null));

        var output = Hook(repo, "postToolUse", Payload(repo, "session", toolName,
            """{"path":"Page.xaml","pattern":"Foreground"}"""));

        repo.ReadState("session").RootElement.GetProperty("recordedFiles").GetArrayLength().Should().Be(0);
        using var response = JsonDocument.Parse(output);
        response.RootElement.TryGetProperty("additionalContext", out _).Should().BeFalse();
    }

    [Fact]
    public void PostToolUse_FixedFile_ReplacesPreviousFindings()
    {
        using var repo = GitFixture.Create();
        repo.Write("Page.xaml", Xaml("<TextBlock Foreground=\"#fff\" />"));
        repo.Commit("baseline");
        Hook(repo, "sessionStart", Payload(repo, "session", null, null));
        Hook(repo, "postToolUse", Payload(repo, "session", "edit",
            """{"path":"Page.xaml"}""", isObjectArgs: true));

        repo.Write("Page.xaml", Xaml("<TextBlock Text=\"Fixed\" />"));
        var output = Hook(repo, "postToolUse", Payload(repo, "session", "edit",
            """{"path":"Page.xaml"}""", isObjectArgs: true));
        Hook(repo, "sessionEnd", Payload(repo, "session", null, null));

        var state = repo.ReadState("session");
        state.RootElement.GetProperty("findings").GetArrayLength().Should().Be(0);
        state.RootElement.GetProperty("findingsByFile").GetProperty("Page.xaml")
            .GetArrayLength().Should().Be(0);
        output.Should().NotContain("hardcoded-color");
        JsonDocument.Parse(File.ReadAllText(repo.SessionFile("session", "request.json")))
            .RootElement.GetProperty("recordedStaticFindings").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public void PostToolUse_AdditionalContext_IsSafelyCapped()
    {
        using var repo = GitFixture.Create();
        var violations = string.Concat(Enumerable.Range(0, 300)
            .Select(_ => "<Button><FontIcon Glyph=\"&#xE700;\" /></Button>"));
        repo.Write("Page.xaml", Xaml(violations));
        repo.Commit("baseline");
        Hook(repo, "sessionStart", Payload(repo, "session", null, null));

        var output = Hook(repo, "postToolUse", Payload(repo, "session", "edit",
            """{"path":"Page.xaml"}""", isObjectArgs: true));
        using var response = JsonDocument.Parse(output);
        var context = response.RootElement.GetProperty("additionalContext").GetString();

        context!.Length.Should().BeLessThanOrEqualTo(12000);
        context.Should().EndWith("inspect state.json for the current full set]");
    }

    [Fact]
    public void PostToolUse_DeletedXaml_IsNotApplicableWithoutBlocker()
    {
        using var repo = GitFixture.Create();
        repo.Write("Page.xaml", Xaml("<TextBlock Text=\"Hello\" />"));
        repo.Commit("baseline");
        Hook(repo, "sessionStart", Payload(repo, "session", null, null));
        File.Delete(Path.Combine(repo.Root, "Page.xaml"));

        var output = Hook(repo, "postToolUse", Payload(repo, "session", "apply_patch",
            """{"patch":"*** Begin Patch\n*** Delete File: Page.xaml\n*** End Patch"}""",
            isObjectArgs: true));
        output.Should().NotContain("xaml-missing");
        Hook(repo, "sessionEnd", Payload(repo, "session", null, null));
        using var result = repo.WaitForResult("session");

        result.RootElement.GetProperty("deterministic").GetProperty("verdict").GetString()
            .Should().Be("NOT_APPLICABLE");
        result.RootElement.GetProperty("verdict").GetString().Should().Be("NOT_APPLICABLE");
        result.RootElement.GetProperty("deterministic").GetProperty("info")[0]
            .GetProperty("rule").GetString().Should().Be("xaml-missing");
    }

    [Theory]
    [InlineData("<TextBlock Foreground=\"#FFF\" />", "hardcoded-color")]
    [InlineData("<TextBlock Foreground=\"#A1B2C3D4\" />", "hardcoded-color")]
    [InlineData("<TextBlock Foreground=\"{StaticResource AccentBrush}\" />", "static-brush")]
    [InlineData("<Setter Property=\"Foreground\" Value=\"#abcdef\" />", "hardcoded-color")]
    [InlineData("<Setter Property=\"Foreground\" Value=\"{StaticResource AccentBrush}\" />", "static-brush")]
    [InlineData("<Button><FontIcon Glyph=\"&#xE700;\" /></Button>", "automation-name")]
    [InlineData("<Button>Open</Button>", "automation-name")]
    [InlineData("<Button Content=\"Open\" />", "automation-name")]
    [InlineData("<TextBox Header=\"Folder\" />", "automation-name")]
    public void StaticAudit_BadXaml_ReportsBlockingRule(string content, string rule)
    {
        using var repo = GitFixture.Create();
        repo.Write("Page.xaml", Xaml(content));

        using var result = RunStatic(repo, "Page.xaml");

        result.RootElement.GetProperty("verdict").GetString().Should().Be("NOT_SIGNED_OFF");
        result.RootElement.GetProperty("findings").EnumerateArray()
            .Should().Contain(x => x.GetProperty("rule").GetString() == rule);
    }

    [Theory]
    [InlineData("<TextBlock Foreground=\"{ThemeResource TextFillColorPrimaryBrush}\" />")]
    [InlineData("<TextBlock Foreground=\"{Binding Mode, Converter={StaticResource MatchModeBrush}}\" />")]
    [InlineData("<Setter Property=\"Foreground\" Value=\"{Binding Mode, Converter={StaticResource MatchModeBrush}}\" />")]
    [InlineData("<Button AutomationProperties.Name=\"Open\"><FontIcon Glyph=\"&#xE700;\" /></Button>")]
    [InlineData("<Button AutomationProperties.Name=\"Open\">Open</Button>")]
    [InlineData("<Button AutomationProperties.LabeledBy=\"LabelId\"><FontIcon Glyph=\"&#xE700;\" /></Button>")]
    public void StaticAudit_CompliantXaml_IsSignedOff(string content)
    {
        using var repo = GitFixture.Create();
        repo.Write("Page.xaml", Xaml(content));

        using var result = RunStatic(repo, "Page.xaml");

        result.RootElement.GetProperty("verdict").GetString().Should().Be("SIGNED_OFF");
        result.RootElement.GetProperty("findings").GetArrayLength().Should().Be(0);
    }

    [Theory]
    [InlineData("<TextBlock FontSize=\"12\" />")]
    [InlineData("<FontIcon Glyph=\"&#xE700;\" FontSize=\"14.5\" />")]
    [InlineData("<TextBlock FontSize=\"{StaticResource CaptionTextBlockFontSize}\" />")]
    [InlineData("<Setter Property=\"FontSize\" Value=\"16\" />")]
    public void StaticAudit_WindowsAppFixedFontSize_ReportsHardcodedFontSize(string content)
    {
        const string page = "src/MediaMatch.App/Pages/Page.xaml";
        using var repo = GitFixture.Create();
        repo.Write(page, Xaml(content));

        using var result = RunStatic(repo, page);

        result.RootElement.GetProperty("verdict").GetString().Should().Be("NOT_SIGNED_OFF");
        result.RootElement.GetProperty("findings").EnumerateArray()
            .Should().Contain(x => x.GetProperty("rule").GetString() == "hardcoded-font-size");
    }

    [Theory]
    [InlineData("src/MediaMatch.App/Pages/Page.xaml", "<TextBlock FontSize=\"{ThemeResource CaptionTextBlockFontSize}\" />")]
    [InlineData("src/MediaMatch.App/Pages/Page.xaml", "<TextBlock FontSize=\"{x:Bind ViewModel.FontPreviewSize, Mode=OneWay}\" />")]
    [InlineData("src/MediaMatch.App/Pages/Page.xaml", "<Setter Property=\"FontSize\" Value=\"{ThemeResource ControlContentThemeFontSize}\" />")]
    [InlineData("src/MediaMatch.App.Web/Pages/Page.xaml", "<TextBlock FontSize=\"12\" />")]
    public void StaticAudit_FontSizeFromTypeScaleOrHeadWithoutIt_IsSignedOff(string page, string content)
    {
        using var repo = GitFixture.Create();
        repo.Write(page, Xaml(content));

        using var result = RunStatic(repo, page);

        result.RootElement.GetProperty("verdict").GetString().Should().Be("SIGNED_OFF");
        result.RootElement.GetProperty("findings").GetArrayLength().Should().Be(0);
    }

    [Theory]
    [InlineData("<TextBlock Text=\"Ready\" />", "SIGNED_OFF")]
    [InlineData("<TextBlock Foreground=\"#FFF\" />", "NOT_SIGNED_OFF")]
    public void StaticAudit_ExtendedWindowsRoot_ReadsXamlWithoutUriFailure(string content, string verdict)
    {
        if (!OperatingSystem.IsWindows()) { return; }
        using var repo = GitFixture.Create();
        repo.Write("Page.xaml", Xaml(content));
        var root = repo.Root.StartsWith(@"\\?\", StringComparison.Ordinal)
            ? repo.Root
            : @"\\?\" + repo.Root;

        var process = RunPowerShell(StaticScript,
            ["-Root", root, "-Files", "Page.xaml"], null, repo.Root);

        process.ExitCode.Should().Be(0, process.Stderr);
        using var result = JsonDocument.Parse(process.Stdout);
        result.RootElement.GetProperty("verdict").GetString().Should().Be(verdict);
        result.RootElement.GetProperty("findings").EnumerateArray()
            .Should().NotContain(x => x.GetProperty("rule").GetString() == "xaml-audit-error");
    }

    [Fact]
    public void StaticAudit_OnlyXamlCodeBehind_RequiresReviewer()
    {
        using var repo = GitFixture.Create();
        repo.Write("Page.xaml.cs", "class Page {}");

        using var result = RunStatic(repo, "Page.xaml.cs");

        result.RootElement.GetProperty("verdict").GetString().Should().Be("SIGNED_OFF");
        result.RootElement.GetProperty("files").GetArrayLength().Should().Be(0);
        result.RootElement.GetProperty("info").EnumerateArray()
            .Should().Contain(x => x.GetProperty("rule").GetString() == "non-xaml-ux-review-required");
    }

    [Fact]
    public void StaticAudit_MissingFilesFrom_IsNotApplicable()
    {
        using var repo = GitFixture.Create();
        var missing = Path.Combine(repo.Root, "missing-changed-files.txt");

        using var result = RunStaticFromFile(repo, missing);

        result.RootElement.GetProperty("verdict").GetString().Should().Be("NOT_APPLICABLE");
        result.RootElement.GetProperty("findings").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public void StaticAudit_EmptyFilesFrom_IsNotApplicable()
    {
        using var repo = GitFixture.Create();
        var empty = repo.Write("empty-changed-files.txt", "");

        using var result = RunStaticFromFile(repo, empty);

        result.RootElement.GetProperty("verdict").GetString().Should().Be("NOT_APPLICABLE");
        result.RootElement.GetProperty("findings").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public void StaticAudit_EmptyFileList_IsNotApplicable()
    {
        using var repo = GitFixture.Create();

        using var result = RunStatic(repo);

        result.RootElement.GetProperty("verdict").GetString().Should().Be("NOT_APPLICABLE");
        result.RootElement.GetProperty("findings").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public void StaticAudit_KeyedThemeDictionary_AllowsThemeColor()
    {
        using var repo = GitFixture.Create();
        repo.Write("Page.xaml", """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <ResourceDictionary.ThemeDictionaries>
                <ResourceDictionary x:Key="Light">
                  <SolidColorBrush x:Key="BrandBrush" Color="#123456" />
                </ResourceDictionary>
                <ResourceDictionary x:Key="Dark">
                  <SolidColorBrush x:Key="BrandBrush" Color="#654321" />
                </ResourceDictionary>
              </ResourceDictionary.ThemeDictionaries>
            </ResourceDictionary>
            """);

        using var result = RunStatic(repo, "Page.xaml");

        result.RootElement.GetProperty("verdict").GetString().Should().Be("SIGNED_OFF");
    }

    [Fact]
    public void StaticAudit_MalformedXml_ReportsParseError()
    {
        using var repo = GitFixture.Create();
        repo.Write("Page.xaml", "<Page><Button></Page>");

        using var result = RunStatic(repo, "Page.xaml");

        result.RootElement.GetProperty("verdict").GetString().Should().Be("NOT_SIGNED_OFF");
        result.RootElement.GetProperty("findings")[0].GetProperty("rule").GetString()
            .Should().Be("malformed-xaml");
    }

    [Fact]
    public void StaticAudit_Finding_HasExactLineNumber()
    {
        using var repo = GitFixture.Create();
        repo.Write("Page.xaml", Xaml("<StackPanel>\n  <TextBlock Foreground=\"#fff\" />\n</StackPanel>"));

        using var result = RunStatic(repo, "Page.xaml");

        result.RootElement.GetProperty("findings")[0].GetProperty("line").GetInt32().Should().Be(4);
    }

    [Fact]
    public void SessionEnd_PreexistingDirtyUnchanged_DoesNotSpawn()
    {
        using var repo = GitFixture.Create();
        repo.Write("Page.xaml", Xaml("<TextBlock Text=\"before\" />"));
        repo.Commit("baseline");
        repo.Write("Page.xaml", Xaml("<TextBlock Text=\"preexisting dirt\" />"));
        Hook(repo, "sessionStart", Payload(repo, "session", null, null));

        Hook(repo, "sessionEnd", Payload(repo, "session", null, null));

        File.Exists(repo.SessionFile("session", "spawned.marker")).Should().BeFalse();
    }

    [Fact]
    public void SessionEnd_FileChangedAfterStart_Spawns()
    {
        using var repo = GitFixture.Create();
        repo.Write("Page.xaml", Xaml("<TextBlock Text=\"before\" />"));
        repo.Commit("baseline");
        Hook(repo, "sessionStart", Payload(repo, "session", null, null));
        repo.Write("Page.xaml", Xaml("<TextBlock Text=\"after\" />"));

        Hook(repo, "sessionEnd", Payload(repo, "session", null, null));

        File.Exists(repo.SessionFile("session", "spawned.marker")).Should().BeTrue();
    }

    [Fact]
    public void SessionEnd_CommitMadeDuringSession_Spawns()
    {
        using var repo = GitFixture.Create();
        repo.Write("Page.xaml", Xaml("<TextBlock Text=\"before\" />"));
        repo.Commit("baseline");
        Hook(repo, "sessionStart", Payload(repo, "session", null, null));
        repo.Write("Page.xaml", Xaml("<TextBlock Text=\"committed change\" />"));
        repo.Commit("UI change");

        Hook(repo, "sessionEnd", Payload(repo, "session", null, null));

        File.Exists(repo.SessionFile("session", "spawned.marker")).Should().BeTrue();
    }

    [Fact]
    public void SessionEnd_NoUiChange_DoesNotSpawn()
    {
        using var repo = GitFixture.Create();
        repo.Write("README.md", "before");
        repo.Commit("baseline");
        Hook(repo, "sessionStart", Payload(repo, "session", null, null));
        repo.Write("README.md", "after");

        Hook(repo, "sessionEnd", Payload(repo, "session", null, null));

        File.Exists(repo.SessionFile("session", "spawned.marker")).Should().BeFalse();
    }

    [Fact]
    public void RecursionGuard_ExitsWithoutState()
    {
        using var repo = GitFixture.Create();
        Hook(repo, "sessionStart", Payload(repo, "session", null, null),
            new Dictionary<string, string> { ["MEDIAMATCH_UX_AUDIT_WORKER"] = "1" });

        Directory.Exists(repo.SessionDirectory("session")).Should().BeFalse();
    }

    [Fact]
    public void SessionEnd_GlobalLock_PreventsReviewerProcess()
    {
        using var repo = GitFixture.Create();
        repo.Write("Page.xaml", Xaml("<TextBlock Text=\"before\" />"));
        repo.Commit("baseline");
        var marker = repo.Write("reviewer-ran.txt", "");
        var stub = repo.WriteReviewerStub(marker, exitCode: 0);
        Hook(repo, "sessionStart", Payload(repo, "session", null, null));
        repo.Write("Page.xaml", Xaml("<TextBlock Text=\"after\" />"));
        Directory.CreateDirectory(Path.Combine(repo.Root, ".squad", ".ux-audit", ".reviewer.lock"));

        Hook(repo, "sessionEnd", Payload(repo, "session", null, null));
        var result = repo.WaitForResult("session");

        File.ReadAllText(marker).Should().BeEmpty();
        result.RootElement.GetProperty("reason").GetString().Should().Contain("lock");
    }

    [Fact]
    public void SessionEnd_StubReviewerFailure_IsRetained()
    {
        using var repo = GitFixture.Create();
        repo.Write("Page.xaml", Xaml("<TextBlock Text=\"before\" />"));
        repo.Commit("baseline");
        var marker = Path.Combine(repo.Root, "reviewer-ran.txt");
        var stub = repo.WriteReviewerStub(marker, exitCode: 17);
        Hook(repo, "sessionStart", Payload(repo, "session", null, null));
        repo.Write("Page.xaml", Xaml("<TextBlock Text=\"after\" />"));

        Hook(repo, "sessionEnd", Payload(repo, "session", null, null), new Dictionary<string, string>
        {
            ["MEDIAMATCH_UX_REVIEWER"] = "1",
            ["MEDIAMATCH_UX_REVIEWER_COMMAND"] = stub
        });
        using var result = repo.WaitForResult("session");

        File.Exists(marker).Should().BeTrue();
        result.RootElement.GetProperty("reviewer").GetProperty("exitCode").GetInt32().Should().Be(17);
        result.RootElement.GetProperty("verdict").GetString().Should().Be("BLOCKED");
    }

    [Theory]
    [InlineData("SIGNED_OFF", "minor", false, "SIGNED_OFF")]
    [InlineData("NOT_SIGNED_OFF", "blocker", false, "NOT_SIGNED_OFF")]
    [InlineData("SIGNED_OFF", "blocker", false, "NOT_SIGNED_OFF")]
    [InlineData("SIGNED_OFF", "minor", true, "BLOCKED")]
    public void SessionEnd_DocumentedReviewerContract_PreservesFindingsAndGates(
        string reviewerVerdict, string severity, bool missingEvidence, string expectedVerdict)
    {
        using var repo = GitFixture.Create();
        repo.Write("Page.xaml", Xaml("<TextBlock Text=\"before\" />"));
        repo.Commit("baseline");
        var response = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            verdict = reviewerVerdict,
            scope = "windows-preview",
            deterministic = new { verdict = "SIGNED_OFF", findings = Array.Empty<object>() },
            reviewer = new
            {
                verdict = reviewerVerdict,
                findings = new[] { new { severity, message = "Retain this visual finding", fix = "Use theme tokens" } },
                blockedChecks = missingEvidence ? new[] { "No live visual tree" } : []
            }
        });
        var stub = repo.Write("contract-reviewer.ps1",
            $"param([string]$ManifestPath)\n'{response}'");
        Hook(repo, "sessionStart", Payload(repo, "session", null, null));
        repo.Write("Page.xaml", Xaml("<TextBlock Text=\"after\" />"));

        Hook(repo, "sessionEnd", Payload(repo, "session", null, null), new Dictionary<string, string>
        {
            ["MEDIAMATCH_UX_REVIEWER"] = "1",
            ["MEDIAMATCH_UX_REVIEWER_COMMAND"] = stub,
            ["MEDIAMATCH_UX_TARGET"] = "sandbox"
        });
        using var result = repo.WaitForResult("session");

        result.RootElement.GetProperty("verdict").GetString().Should().Be(expectedVerdict);
        var reviewer = result.RootElement.GetProperty("reviewer");
        reviewer.GetProperty("status").GetString().Should().Be("RUN");
        reviewer.GetProperty("findings")[0].GetProperty("message").GetString()
            .Should().Be("Retain this visual finding");
        reviewer.GetProperty("blockedChecks").GetArrayLength().Should().Be(missingEvidence ? 1 : 0);
    }

    [Fact]
    public void WaitForResult_WorkerStillWriting_DoesNotReadPartialResult()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var repo = GitFixture.Create();
        Directory.CreateDirectory(repo.SessionDirectory("session"));
        using var writer = File.Create(repo.SessionFile("session", "result.json"));
        writer.Write("{"u8);
        writer.Flush();

        var read = () => repo.WaitForResult("session", timeoutMilliseconds: 150);
        read.Should().Throw<TimeoutException>().WithMessage("*result.json*")
            .WithInnerException<IOException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("true")]
    [InlineData(" 1")]
    public void SessionEnd_ReviewerNotExplicitlyOptedIn_SkipsModelReviewerAndKeepsDeterministicResult(
        string? optIn)
    {
        using var repo = GitFixture.Create();
        repo.Write("Page.xaml", Xaml("<TextBlock Text=\"before\" />"));
        repo.Commit("baseline");
        var marker = Path.Combine(repo.Root, "reviewer-ran.txt");
        var stub = repo.WriteReviewerStub(marker, exitCode: 0);
        Hook(repo, "sessionStart", Payload(repo, "session", null, null));
        repo.Write("Page.xaml", Xaml("<TextBlock Foreground=\"#fff\" />"));
        var environment = new Dictionary<string, string> { ["MEDIAMATCH_UX_REVIEWER_COMMAND"] = stub };
        if (optIn is not null) { environment["MEDIAMATCH_UX_REVIEWER"] = optIn; }

        Hook(repo, "sessionEnd", Payload(repo, "session", null, null), environment);
        using var result = repo.WaitForResult("session");

        File.Exists(marker).Should().BeFalse();
        result.RootElement.GetProperty("deterministic").GetProperty("verdict").GetString()
            .Should().Be("NOT_SIGNED_OFF");
        result.RootElement.GetProperty("verdict").GetString().Should().Be("NOT_SIGNED_OFF");
        result.RootElement.GetProperty("reviewer").GetProperty("detail").GetString()
            .Should().Contain("MEDIAMATCH_UX_REVIEWER=1");
    }

    [Fact]
    public void SessionEnd_DefaultEnvironment_RecordsDeterministicBlockedResult()
    {
        using var repo = GitFixture.Create();
        repo.Write("Page.xaml", Xaml("<TextBlock Text=\"before\" />"));
        repo.Commit("baseline");
        Hook(repo, "sessionStart", Payload(repo, "session", null, null));
        repo.Write("Page.xaml", Xaml("<TextBlock Foreground=\"#fff\" />"));

        Hook(repo, "sessionEnd", Payload(repo, "session", null, null));
        using var result = repo.WaitForResult("session");

        result.RootElement.GetProperty("deterministic").GetProperty("verdict").GetString()
            .Should().Be("NOT_SIGNED_OFF");
        result.RootElement.GetProperty("reviewer").GetProperty("status").GetString()
            .Should().Be("BLOCKED");
        result.RootElement.GetProperty("reviewer").GetProperty("detail").GetString()
            .Should().Contain("not run");
    }

    [Fact]
    public void SessionEnd_OnlyXamlCodeBehind_WithoutReviewer_IsBlocked()
    {
        using var repo = GitFixture.Create();
        repo.Write("MainWindow.xaml.cs", "class MainWindow {}");
        repo.Commit("baseline");
        Hook(repo, "sessionStart", Payload(repo, "session", null, null));
        repo.Write("MainWindow.xaml.cs", "class MainWindow { void Changed() {} }");

        Hook(repo, "sessionEnd", Payload(repo, "session", null, null));
        using var result = repo.WaitForResult("session");

        result.RootElement.GetProperty("deterministic").GetProperty("verdict").GetString()
            .Should().Be("SIGNED_OFF");
        result.RootElement.GetProperty("verdict").GetString().Should().Be("BLOCKED");
        result.RootElement.GetProperty("reviewer").GetProperty("status").GetString()
            .Should().Be("BLOCKED");
    }

    [Fact]
    public void SessionEnd_OnlyXamlCodeBehind_WithReviewer_IsInvoked()
    {
        using var repo = GitFixture.Create();
        repo.Write("MainWindow.xaml.cs", "class MainWindow {}");
        repo.Commit("baseline");
        var marker = Path.Combine(repo.Root, "reviewer-ran.txt");
        var stub = repo.WriteReviewerStub(marker, exitCode: 17);
        Hook(repo, "sessionStart", Payload(repo, "session", null, null));
        repo.Write("MainWindow.xaml.cs", "class MainWindow { void Changed() {} }");

        Hook(repo, "sessionEnd", Payload(repo, "session", null, null), new Dictionary<string, string>
        {
            ["MEDIAMATCH_UX_REVIEWER"] = "1",
            ["MEDIAMATCH_UX_REVIEWER_COMMAND"] = stub
        });
        using var ignored = repo.WaitForResult("session");

        File.Exists(marker).Should().BeTrue();
    }

    [Fact]
    public void SessionEnd_OnlyDeletedXaml_IsNotApplicableAndSkipsReviewer()
    {
        using var repo = GitFixture.Create();
        repo.Write("Page.xaml", Xaml("<TextBlock Text=\"Hello\" />"));
        repo.Commit("baseline");
        var marker = Path.Combine(repo.Root, "reviewer-ran.txt");
        var stub = repo.WriteReviewerStub(marker, exitCode: 0);
        Hook(repo, "sessionStart", Payload(repo, "session", null, null));
        File.Delete(Path.Combine(repo.Root, "Page.xaml"));
        Hook(repo, "postToolUse", Payload(repo, "session", "apply_patch",
            """{"patch":"*** Begin Patch\n*** Delete File: Page.xaml\n*** End Patch"}""",
            isObjectArgs: true));

        Hook(repo, "sessionEnd", Payload(repo, "session", null, null), new Dictionary<string, string>
        {
            ["MEDIAMATCH_UX_REVIEWER"] = "1",
            ["MEDIAMATCH_UX_REVIEWER_COMMAND"] = stub
        });
        using var result = repo.WaitForResult("session");

        result.RootElement.GetProperty("verdict").GetString().Should().Be("NOT_APPLICABLE");
        result.RootElement.GetProperty("reviewer").GetProperty("status").GetString()
            .Should().Be("NOT_APPLICABLE");
        File.Exists(marker).Should().BeFalse();
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("sandbox", true)]
    [InlineData("host", false)]
    [InlineData("Sandbox", false)]
    public void SessionEnd_ReviewerToolArgs_KeepWinAppShellDisabledForEveryTarget(
        string? target,
        bool authorizesLiveUi)
    {
        using var repo = GitFixture.Create();
        repo.Write("Page.xaml", Xaml("<TextBlock Text=\"before\" />"));
        repo.Commit("baseline");
        var marker = repo.Write("reviewer-ran.txt", "");
        var stub = repo.WriteReviewerStub(marker, exitCode: 17);
        var argsPath = Path.Combine(repo.Root, "reviewer-args.json");
        Hook(repo, "sessionStart", Payload(repo, "session", null, null));
        repo.Write("Page.xaml", Xaml("<TextBlock Text=\"after\" />"));
        var environment = new Dictionary<string, string>
        {
            ["MEDIAMATCH_UX_REVIEWER"] = "1",
            ["MEDIAMATCH_UX_REVIEWER_COMMAND"] = stub,
            ["MEDIAMATCH_UX_REVIEWER_ARGUMENTS_PATH"] = argsPath
        };
        if (target is not null) { environment["MEDIAMATCH_UX_TARGET"] = target; }

        Hook(repo, "sessionEnd", Payload(repo, "session", null, null), environment);
        using var ignored = repo.WaitForResult("session");
        using var args = JsonDocument.Parse(File.ReadAllText(argsPath));

        var allowedTools = args.RootElement.GetProperty("allowedToolArguments").EnumerateArray()
            .Select(x => x.GetString()).ToArray();
        allowedTools.Should().BeEmpty();
        allowedTools.Should().NotContain(
            argument => argument != null &&
                argument.Contains("winapp", StringComparison.OrdinalIgnoreCase));
        allowedTools.Should().NotContain(
            argument => argument != null &&
                argument.Contains("--allow-all-tools", StringComparison.OrdinalIgnoreCase));
        args.RootElement.GetProperty("liveUi").GetString()
            .Should().Be(authorizesLiveUi ? "AUTHORIZED" : "BLOCKED");
    }

    [Fact]
    public void Workflow_UsesMergeBaseAndExcludesDeletedFiles()
    {
        var workflow = File.ReadAllText(Path.Combine(RepoRoot, ".github", "workflows", "ux-audit.yml"));

        workflow.Should().Contain(
            "git diff --name-only --diff-filter=d \"$env:UX_BASE_SHA...$env:UX_HEAD_SHA\"");
        workflow.Split("if: always()").Length.Should().BeGreaterThan(4);
    }

    [Fact]
    public void Workflow_EmptyChangedList_WritesChangedFilesFile()
    {
        var workflow = File.ReadAllText(Path.Combine(RepoRoot, ".github", "workflows", "ux-audit.yml"));

        workflow.Should().Contain(
            "Set-Content -LiteralPath artifacts/ux-audit/changed-files.txt -Value @($filtered)");
    }

    [Fact]
    public void Workflow_ConfinesArtifactDetailsAndAllowlistsVerdicts()
    {
        var workflow = File.ReadAllText(Path.Combine(RepoRoot, ".github", "workflows", "ux-audit.yml"));

        workflow.Should().Contain(
            "@('SIGNED_OFF', 'NOT_SIGNED_OFF', 'BLOCKED', 'NOT_APPLICABLE')");
        workflow.Should().Contain("$fenceLength = [Math]::Max(3, ([int]$maxBacktickRun.Maximum) + 1)");
        var openFence = workflow.IndexOf("          $fence", StringComparison.Ordinal);
        var details = workflow.IndexOf("          $details", openFence + 1, StringComparison.Ordinal);
        var closeFence = workflow.IndexOf("          $fence", details + 1, StringComparison.Ordinal);
        openFence.Should().BeGreaterThanOrEqualTo(0);
        details.Should().BeGreaterThan(openFence);
        closeFence.Should().BeGreaterThan(details);
    }

    private static string Hook(
        GitFixture repo,
        string mode,
        string payload,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var process = RunPowerShell(
            HookScript,
            ["-Mode", mode],
            payload,
            repo.Root,
            environment);
        process.ExitCode.Should().Be(0, process.Stderr);
        return process.Stdout;
    }

    private static JsonDocument RunStatic(GitFixture repo, params string[] files)
    {
        var arguments = new List<string> { "-Root", repo.Root };
        if (files.Length > 0) { arguments.AddRange(["-Files", .. files]); }
        var process = RunPowerShell(
            StaticScript,
            arguments.ToArray(),
            null,
            repo.Root);
        process.ExitCode.Should().Be(0, process.Stderr);
        return JsonDocument.Parse(process.Stdout);
    }

    private static JsonDocument RunStaticFromFile(GitFixture repo, string filesFrom)
    {
        var process = RunPowerShell(
            StaticScript,
            ["-Root", repo.Root, "-FilesFrom", filesFrom],
            null,
            repo.Root);
        process.ExitCode.Should().Be(0, process.Stderr);
        return JsonDocument.Parse(process.Stdout);
    }

    private static PowerShellResult RunPowerShell(
        string script,
        string[] arguments,
        string? input,
        string workingDirectory,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "pwsh",
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = input is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(script);
        foreach (var argument in arguments) { startInfo.ArgumentList.Add(argument); }
        startInfo.Environment.Remove("MEDIAMATCH_UX_REVIEWER");
        startInfo.Environment.Remove("MEDIAMATCH_UX_TARGET");
        startInfo.Environment.Remove("MEDIAMATCH_UX_REVIEWER_COMMAND");
        if (environment is not null)
        {
            foreach (var pair in environment) { startInfo.Environment[pair.Key] = pair.Value; }
        }
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("pwsh did not start.");
        if (input is not null)
        {
            process.StandardInput.Write(input);
            process.StandardInput.Close();
        }
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return new PowerShellResult(process.ExitCode, stdout, stderr);
    }

    private static string Payload(
        GitFixture repo,
        string sessionId,
        string? toolName,
        string? toolArgs,
        bool isObjectArgs = false)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("sessionId", sessionId);
            writer.WriteNumber("timestamp", 1);
            writer.WriteString("cwd", repo.Root);
            if (toolName is not null) { writer.WriteString("toolName", toolName); }
            if (toolArgs is not null)
            {
                writer.WritePropertyName("toolArgs");
                if (isObjectArgs)
                {
                    using var args = JsonDocument.Parse(toolArgs);
                    args.RootElement.WriteTo(writer);
                }
                else
                {
                    writer.WriteStringValue(toolArgs);
                }
            }
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string Xaml(string body) =>
        $"""
         <Page xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
         {body}
         </Page>
         """;

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, ".github", "hooks", "scripts", "ux-audit.ps1")))
            {
                return directory.FullName;
            }
            directory = directory.Parent;
        }
        throw new InvalidOperationException("Could not locate repository root.");
    }

    private sealed record PowerShellResult(int ExitCode, string Stdout, string Stderr);

    private sealed class GitFixture : IDisposable
    {
        private GitFixture(string root) => Root = root;

        public string Root { get; }

        public static GitFixture Create()
        {
            var baseDirectory = Path.Combine(RepoRoot, ".ux-audit-test-temp");
            Directory.CreateDirectory(baseDirectory);
            var root = Path.Combine(baseDirectory, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            Git(root, "init");
            Git(root, "config", "user.email", "ux-audit@example.invalid");
            Git(root, "config", "user.name", "UX Audit Test");
            return new GitFixture(root);
        }

        public string Write(string relative, string content)
        {
            var path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
            return path;
        }

        public void Commit(string message)
        {
            Git(Root, "add", ".");
            Git(Root, "commit", "-m", message);
        }

        public string SessionDirectory(string sessionId)
        {
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sessionId))).ToLowerInvariant();
            return Path.Combine(Root, ".squad", ".ux-audit", hash);
        }

        public string SessionFile(string sessionId, string name) =>
            Path.Combine(SessionDirectory(sessionId), name);

        public JsonDocument ReadState(string sessionId) =>
            JsonDocument.Parse(File.ReadAllText(SessionFile(sessionId, "state.json")));

        public JsonDocument WaitForResult(string sessionId, int timeoutMilliseconds = 60000)
        {
            const int sharingViolation = unchecked((int)0x80070020);
            var path = SessionFile(sessionId, "result.json");
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);
            IOException? lastSharingViolation = null;
            while (DateTime.UtcNow < deadline)
            {
                if (File.Exists(path) && new FileInfo(path).Length > 0)
                {
                    try
                    {
                        return JsonDocument.Parse(File.ReadAllText(path));
                    }
                    catch (IOException ex) when (ex.HResult == sharingViolation)
                    {
                        // Set-Content can flush bytes before releasing its Windows write handle.
                        lastSharingViolation = ex;
                    }
                }
                Thread.Sleep(50);
            }
            throw new TimeoutException($"UX worker did not finish writing {path}.", lastSharingViolation);
        }

        public string WriteReviewerStub(string marker, int exitCode)
        {
            var path = Path.Combine(Root, "reviewer-stub.ps1");
            File.WriteAllText(path, $$"""
                param([string]$ManifestPath)
                Set-Content -LiteralPath "{{marker.Replace("\\", "\\\\")}}" -Value $ManifestPath -Encoding utf8
                exit {{exitCode}}
                """);
            return path;
        }

        public void Dispose()
        {
            for (var attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
                    {
                        File.SetAttributes(file, FileAttributes.Normal);
                    }
                    Directory.Delete(Root, recursive: true);
                    break;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(50);
                }
            }
        }

        private static void Git(string root, params string[] arguments)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "git",
                WorkingDirectory = root,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (var argument in arguments) { startInfo.ArgumentList.Add(argument); }
            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("git did not start.");
            var stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed: {stderr}");
            }
        }
    }
}
