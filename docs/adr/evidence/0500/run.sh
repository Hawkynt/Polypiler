#!/bin/bash
# Reproduces agreement.tsv and summary.txt of ADR 0500:
#   bash docs/adr/evidence/0500/run.sh
# The project file is generated in a temporary directory and not committed: every *.csproj of the
# repository is subject to the module rules, and the harness is not a module.
set -euo pipefail
export LC_ALL=C DOTNET_CLI_UI_LANGUAGE=en DOTNET_NOLOGO=1
here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../../../.." && pwd)"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT

cat > "$tmp/Harness.csproj" <<XML
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <LangVersion>latest</LangVersion>
    <Nullable>enable</Nullable>
    <ImplicitUsings>disable</ImplicitUsings>
    <InvariantGlobalization>true</InvariantGlobalization>
    <OutputType>Exe</OutputType>
    <RootNamespace>InstructionDescriptions</RootNamespace>
    <IsPackable>false</IsPackable>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="$here/harness/*.cs" />
    <ProjectReference Include="$repo/Polypiler.Core.MachineSemantics/Polypiler.Core.MachineSemantics.csproj" />
  </ItemGroup>
</Project>
XML

dotnet run -c Release --project "$tmp/Harness.csproj" -- "$repo" "$here"
