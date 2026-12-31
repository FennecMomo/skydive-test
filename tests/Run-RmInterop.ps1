# Optional local integration against ResourceManager's loopback software-interop fixture.
# This adapts the fixture's BidDesk-specific filenames only in a disposable build directory.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ResourceManagerRoot,
    [Parameter(Mandatory)][string]$FixtureDirectory,
    [Parameter(Mandatory)][string]$Work
)
$ErrorActionPreference='Stop'
$tool=Join-Path $ResourceManagerRoot 'tools\ServerChecks'
$binary=Join-Path $tool 'bin\Release\net10.0-windows'
if(!(Test-Path -LiteralPath "$binary\ResourceManager.Core.dll")){throw 'Build ResourceManager tools/ServerChecks -c Release first.'}
$dir=[IO.Path]::GetFullPath($Work)
if((Test-Path -LiteralPath $dir) -or !$dir.StartsWith([IO.Path]::GetTempPath(),[StringComparison]::OrdinalIgnoreCase)){throw 'A fresh temporary folder is required.'}
$seed=[IO.Directory]::CreateDirectory("$dir\seed").FullName
$clone=[IO.Directory]::CreateDirectory("$dir\checks").FullName
[IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $FixtureDirectory 'SkydiveService.Update-0.3.90.0-win-x64.zip'),$seed)
$offer=(Resolve-Path -LiteralPath "$FixtureDirectory\SkydiveService.Update-0.3.91.0-win-x64.zip").Path
foreach($item in Get-ChildItem -LiteralPath $tool -Filter '*.cs' -File){
    if($item.Name -ne 'SoftwareInteropChecks.cs'){Copy-Item -LiteralPath $item.FullName -Destination $clone;continue}
    $cs=[IO.File]::ReadAllText($item.FullName)
    $cs=$cs.Replace('Directory.Exists(Path.Combine(source, "Web")) && File.Exists(Path.Combine(source, "Agent", "BidDesk.Mcp.exe"))','File.Exists(Path.Combine(source, "SkydiveService.exe")) && File.Exists(Path.Combine(source, "SkydivePanel.exe")) && File.Exists(Path.Combine(source, "SkydivePrompt.exe"))')
    $cs=$cs.Replace('BidDesk','SkydiveService.Update').Replace('标书填报客户端','Skydive Service')
    if(!$cs.Contains('IsLoopback') -or !$cs.Contains('SkydivePrompt.exe') -or !$cs.Contains('clock.Now.AddMinutes(16)')){throw 'Unexpected RM integration fixture revision.'}
    [IO.File]::WriteAllText("$clone\$($item.Name)",$cs)
}
$references=foreach($assembly in Get-ChildItem -LiteralPath $binary -File -Filter '*.dll'|Where-Object Name -ne 'ResourceManager.ServerChecks.dll'){
    '<Reference Include="'+$assembly.BaseName+'"><HintPath>'+[Security.SecurityElement]::Escape($assembly.FullName)+'</HintPath></Reference>'
}
@"
<Project Sdk="Microsoft.NET.Sdk">
 <PropertyGroup>
  <OutputType>Exe</OutputType><AssemblyName>ResourceManager.ServerChecks</AssemblyName>
  <TargetFramework>net10.0-windows</TargetFramework><UseWPF>true</UseWPF>
  <ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>
  <NuGetAudit>false</NuGetAudit>
 </PropertyGroup>
 <ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App"/>$($references -join ' ')</ItemGroup>
</Project>
"@|Set-Content -LiteralPath "$clone\Check.csproj" -Encoding utf8
$before=$env:SKYDIVE_DEV_INSTANCE
$log=$env:RM_SOFTWARE_INTEROP_LOG
try{
    Push-Location -LiteralPath $clone
    $env:SKYDIVE_DEV_INSTANCE=[guid]::NewGuid().ToString('N')
    $env:RM_SOFTWARE_INTEROP_LOG="$dir\interop.log"
    & dotnet build .\Check.csproj -c Release --nologo -v:q
    if($LASTEXITCODE -ne 0){throw 'RM fixture build failed.'}
    $output="$clone\bin\Release\net10.0-windows"
    Copy-Item -LiteralPath "$binary\runtimes\win-x64\native\e_sqlite3.dll" -Destination $output
    & "$output\ResourceManager.ServerChecks.exe" --software-interop $seed $offer
    if($LASTEXITCODE -ne 0){throw 'RM interop failed.'}
}finally{
    Pop-Location
    $env:SKYDIVE_DEV_INSTANCE=$before
    $env:RM_SOFTWARE_INTEROP_LOG=$log
}
