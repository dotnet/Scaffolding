# Licensed to the .NET Foundation under one or more agreements.
# The .NET Foundation licenses this file to you under the MIT license.

param(
    [Parameter(Mandatory)][string] $LocalFeed,
    [Parameter(Mandatory)][string] $Version,
    [string] $MismatchedDesignVersion = '10.0.2'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$designPackage = 'Microsoft.VisualStudio.Web.CodeGeneration.Design'
$worker = 'dotnet-aspnet-codegenerator-design.dll'
$feed = (Resolve-Path -LiteralPath $LocalFeed).Path
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$root = Join-Path ([IO.Path]::GetTempPath()) ("scaffolding-worker-" + [guid]::NewGuid())
$oldTrace = $env:DOTNET_HOST_TRACE
$oldTraceFile = $env:DOTNET_HOST_TRACEFILE
$oldNodeReuse = $env:MSBUILDDISABLENODEREUSE

function Invoke-Dotnet {
    dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $args failed with exit code $LASTEXITCODE." }
}

function Get-ProductVersion($path) {
    $productVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($path).ProductVersion
    if (!$productVersion) { throw "Missing assembly product version: $path" }
    return ($productVersion -split '\+', 2)[0]
}

function Get-ProjectWorker($packageVersion) {
    $assets = Get-Content (Join-Path $app 'obj/project.assets.json') -Raw | ConvertFrom-Json
    $package = $assets.libraries.PSObject.Properties["$designPackage/$packageVersion"]
    if (!$package -or $package.Value.type -ne 'package') {
        throw "The application did not resolve $designPackage $packageVersion."
    }
    foreach ($folder in $assets.packageFolders.PSObject.Properties.Name) {
        $candidate = Join-Path $folder "$($package.Value.path)/lib/net10.0/$worker"
        if (Test-Path -LiteralPath $candidate) { return $candidate }
    }
    throw "The resolved Design package does not contain a .NET 10 worker."
}

function Invoke-Scaffolding($controller, $trace) {
    $env:DOTNET_HOST_TRACE = '1'
    $env:DOTNET_HOST_TRACEFILE = $trace
    try {
        $env:MSBUILDDISABLENODEREUSE = '1'
        # Windows PowerShell turns redirected native stderr into nonterminating errors.
        $ErrorActionPreference = 'Continue'
        $lines = & $tool controller -name $controller --no-build 2>&1
        return @{ ExitCode = $LASTEXITCODE; Output = ($lines | Out-String) }
    }
    finally {
        $env:DOTNET_HOST_TRACE = $oldTrace
        $env:DOTNET_HOST_TRACEFILE = $oldTraceFile
    }
}

if ($Version -eq $MismatchedDesignVersion) { throw 'The two package versions must differ.' }
foreach ($id in 'dotnet-aspnet-codegenerator', $designPackage) {
    if (!(Test-Path -LiteralPath (Join-Path $feed "$id.$Version.nupkg"))) {
        throw "Missing $id $Version in the local feed."
    }
}

New-Item -ItemType Directory -Path $root | Out-Null
Push-Location $root
try {
    Copy-Item -LiteralPath (Join-Path $repo 'global.json') -Destination $root
    $toolPath = Join-Path $root 'tools'
    Invoke-Dotnet tool install dotnet-aspnet-codegenerator --tool-path $toolPath --source $feed --version $Version
    $tool = (Get-Command (Join-Path $toolPath 'dotnet-aspnet-codegenerator')).Source
    [xml] $config = Get-Content (Join-Path $repo 'NuGet.config') -Raw
    foreach ($source in @{ key = 'local-scaffolding'; value = $feed }, @{ key = 'nuget.org'; value = 'https://api.nuget.org/v3/index.json' }) {
        $element = $config.CreateElement('add')
        $element.SetAttribute('key', $source.key)
        $element.SetAttribute('value', $source.value)
        $config.configuration.packageSources.AppendChild($element) | Out-Null
    }
    $config.Save((Join-Path $root 'NuGet.config'))

    $app = Join-Path $root 'WorkerTestApp'
    Invoke-Dotnet new mvc --framework net10.0 --output $app --no-restore
    Set-Location $app
    Invoke-Dotnet add package $designPackage --version $Version --no-restore
    Invoke-Dotnet build --nologo
    if ((Get-ProductVersion (Get-ProjectWorker $Version)) -cne $Version) {
        throw "The matching Design worker must have assembly product version $Version."
    }

    $trace = Join-Path $root 'matching.log'
    $result = Invoke-Scaffolding 'MatchingController' $trace
    Write-Host $result.Output
    if ($result.ExitCode -ne 0 -or !(Test-Path 'MatchingController.cs')) {
        throw 'The installed bundled worker did not generate the controller.'
    }
    $installedWorkerPattern = '^Launch host:.* app: (?:' + [regex]::Escape('\\?\') + ')?(' + [regex]::Escape($toolPath) +
        '[/\\].+[/\\]workers[/\\]net10\.0[/\\]' + [regex]::Escape($worker) + '),'
    $launch = Select-String -LiteralPath $trace -Pattern $installedWorkerPattern | Select-Object -First 1
    if (!$launch) { throw 'The .NET 10 worker was not launched from the installed tool.' }
    $bundledWorker = Get-Item -LiteralPath $launch.Matches[0].Groups[1].Value
    $driver = Join-Path $bundledWorker.Directory.Parent.Parent.FullName 'dotnet-aspnet-codegenerator.dll'
    if ((Get-ProductVersion $driver) -cne $Version -or (Get-ProductVersion $bundledWorker.FullName) -cne $Version) {
        throw "The installed CLI and bundled worker must have assembly product version $Version."
    }

    Invoke-Dotnet add package $designPackage --version $MismatchedDesignVersion --no-restore
    Invoke-Dotnet build --nologo
    $projectVersion = Get-ProductVersion (Get-ProjectWorker $MismatchedDesignVersion)
    if ($projectVersion -ceq $Version) { throw 'The mismatch fixture must have a different assembly product version.' }
    $trace = Join-Path $root 'mismatching.log'
    $result = Invoke-Scaffolding 'MismatchingController' $trace
    Write-Host $result.Output
    if ($result.ExitCode -eq 0 -or (Test-Path 'MismatchingController.cs') -or
        !$result.Output.Contains("assembly product version '$Version'") -or
        !$result.Output.Contains("assembly product version '$projectVersion'") -or
        (Select-String -LiteralPath $trace -Pattern '^Launch host:.*app:.*dotnet-aspnet-codegenerator-design\.dll,' -Quiet)) {
        throw 'The installed tool did not reject the mismatch before dispatch.'
    }
    Write-Host 'Installed worker dispatch passed for matching and mismatched Design packages.'
}
finally {
    $env:MSBUILDDISABLENODEREUSE = $oldNodeReuse
    Pop-Location
    Remove-Item -LiteralPath $root -Recurse -Force
}
