<#
.SYNOPSIS
    Checks that the template for plugins still creates a project that builds.

.DESCRIPTION
    Packs templates/Meerkat.Templates, creates a plugin from the package the way "dotnet new
    meerkat-plugin" does, and builds it. The plugin is built against the contracts from nuget.org,
    as a plugin outside this repository is.

    The template is installed into a folder of its own, so the templates of the user are left alone.

.EXAMPLE
    ./build/Test-Template.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
# Outside the repository, so that the plugin does not inherit Directory.Build.props.
$work = Join-Path ([System.IO.Path]::GetTempPath()) "meerkat-template-$([guid]::NewGuid().ToString('N'))"
$hive = Join-Path $work 'hive'
$name = 'Contoso.Deploys'
$plugin = Join-Path $work $name

function Invoke-Dotnet {
    dotnet @args | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($args[0]) $($args[1]) failed."
    }
}

try {
    Invoke-Dotnet pack (Join-Path $repositoryRoot 'templates\Meerkat.Templates\Meerkat.Templates.csproj') `
        --configuration Release --output $work --nologo
    $package = Get-Item (Join-Path $work 'DominiqueBoerner.Meerkat.Templates.*.nupkg')

    Invoke-Dotnet new install $package.FullName --debug:custom-hive $hive
    Invoke-Dotnet new meerkat-plugin --name $name --output $plugin --debug:custom-hive $hive

    # The names of the project decide what the widget and its id are called.
    $widget = Join-Path $plugin 'DeploysWidget.cs'
    foreach ($file in "$name.csproj", 'DeploysWidget.cs', 'DeploysView.xaml', 'DeploysView.xaml.cs') {
        if (-not (Test-Path (Join-Path $plugin $file))) {
            throw "The template did not create $file."
        }
    }
    $source = [System.IO.File]::ReadAllText($widget)
    foreach ($expected in "namespace $name;", 'class DeploysWidget', '"contoso-deploys"') {
        if (-not $source.Contains($expected)) {
            throw "DeploysWidget.cs does not hold '$expected'."
        }
    }

    Invoke-Dotnet build $plugin --configuration Release --nologo -warnaserror

    $output = Join-Path $plugin 'bin\Release\net10.0-windows'
    if (-not (Test-Path (Join-Path $output "$name.dll"))) {
        throw "The build did not write $name.dll."
    }
    # Meerkat brings the contracts itself; a copy next to the plugin would only be ignored.
    if (Test-Path (Join-Path $output 'Meerkat.Abstractions.dll')) {
        throw 'The build copied Meerkat.Abstractions.dll next to the plugin.'
    }
}
finally {
    if (Test-Path $work) {
        Remove-Item $work -Recurse -Force
    }
}

Write-Host 'The template creates a plugin that builds.'
