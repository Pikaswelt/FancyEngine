# Run with PowerShell and the .NET 9 SDK on Windows. Optional arguments are project roots.
$ErrorActionPreference = 'Stop'
$dir = [IO.Directory]::CreateTempSubdirectory('FancyImportTests')
$project = [Security.SecurityElement]::Escape((Resolve-Path "$PSScriptRoot/../FancyEngine.csproj").Path)
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0-windows10.0.19041.0</TargetFramework>
    <UseWPF>true</UseWPF>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup><ProjectReference Include="$project"/></ItemGroup>
</Project>
"@ | Set-Content "$dir/Checks.csproj"
Copy-Item "$PSScriptRoot/ImportChecks.cs.txt" "$dir/Program.cs"
dotnet run --project "$dir/Checks.csproj" -- @args
if ($LASTEXITCODE) { throw "Import checks failed ($LASTEXITCODE)" }
