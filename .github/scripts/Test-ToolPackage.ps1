param(
    [Parameter(Mandatory)]
    [string] $PackageDirectory,
    [Parameter(Mandatory)]
    [string] $Version
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PackageDirectory = (Resolve-Path -LiteralPath $PackageDirectory).Path
$package = Join-Path $PackageDirectory "Basic.Tiger.$Version.nupkg"
$archive = [System.IO.Compression.ZipFile]::OpenRead($package)
try
{
    $payload = 'tools/net10.0/any'
    $requiredFiles = @(
        "$payload/DotnetToolSettings.xml",
        "$payload/tiger.dll",
        "$payload/tiger.deps.json",
        "$payload/tiger.runtimeconfig.json",
        "$payload/Tiger.Core.dll",
        "$payload/Azure.Identity.dll",
        "$payload/Spectre.Console.Cli.dll"
    )
    $skillsDirectory = Join-Path $PSScriptRoot '..\..\src\Tiger\skills'
    foreach ($skill in Get-ChildItem -LiteralPath $skillsDirectory -Recurse -File -Filter '*.md')
    {
        $relativePath = [System.IO.Path]::GetRelativePath($skillsDirectory, $skill.FullName).Replace('\', '/')
        $requiredFiles += "$payload/skills/$relativePath"
    }
    foreach ($file in $requiredFiles)
    {
        if ($null -eq $archive.GetEntry($file))
        {
            throw "Tool package is missing '$file'."
        }
    }
}
finally
{
    $archive.Dispose()
}

$toolDirectory = Join-Path ([System.IO.Path]::GetTempPath()) "tiger-tool-test-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $toolDirectory | Out-Null
try
{
    $config = Join-Path $toolDirectory 'NuGet.Config'
    Set-Content -LiteralPath $config -Value '<configuration><packageSources><clear /></packageSources></configuration>'
    dotnet tool install Basic.Tiger --tool-path $toolDirectory --version $Version --no-cache `
        --configfile $config --add-source $PackageDirectory
    if ($LASTEXITCODE -ne 0)
    {
        throw "Tool installation failed with exit code $LASTEXITCODE."
    }

    $executable = Join-Path $toolDirectory 'tiger'
    if ($IsWindows)
    {
        $executable += '.exe'
    }
    foreach ($command in @('', 'azdo', 'helix'))
    {
        $arguments = @('--help')
        if ($command)
        {
            $arguments = @($command, '--help')
        }
        & $executable @arguments
        if ($LASTEXITCODE -ne 0)
        {
            throw "Tool command '$command --help' failed with exit code $LASTEXITCODE."
        }
    }
}
finally
{
    Remove-Item -LiteralPath $toolDirectory -Recurse -Force
}
