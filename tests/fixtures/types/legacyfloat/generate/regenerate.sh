#!/bin/sh
# Regenerates tests/fixtures/types/legacyfloat/vectors.tsv from FrameworkExtensions' IbmFloat32.cs and
# VaxFloat.cs at the pin of tooling/corpus/corpus.yaml, and records the SDK's version.
# Usage: regenerate.sh <C--FrameworkExtensions checkout at be3e13cbbe28dd54cc973c64b84cd71e1147f95f> <work directory>
set -eu
here=$(cd "$(dirname "$0")" && pwd)
checkout=$1
work=$2
test "$(git -C "$checkout" rev-parse HEAD)" = be3e13cbbe28dd54cc973c64b84cd71e1147f95f
mkdir -p "$work"
cp "$checkout/Corlib.Extensions/System/DataTypes/IbmFloat32.cs" "$checkout/Corlib.Extensions/System/DataTypes/VaxFloat.cs" "$here/Generate.cs" "$work/"
cat > "$work/LegacyFloatOracle.csproj" <<'PROJECT'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>disable</ImplicitUsings>
    <NoWarn>CS1591;CS8981</NoWarn>
  </PropertyGroup>
</Project>
PROJECT
dotnet build "$work/LegacyFloatOracle.csproj" -c Release -o "$work/bin" > "$work/build.log"
dotnet "$work/bin/LegacyFloatOracle.dll" > "$here/../vectors.tsv"
echo "dotnet $(dotnet --version)" > "$here/versions.txt"
