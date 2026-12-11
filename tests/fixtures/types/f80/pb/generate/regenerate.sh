#!/bin/sh
# Regenerates tests/fixtures/types/f80/pb/pb.tsv from PB-Compiler's Extended80.cs and FloatRounding.cs at the
# pin of tooling/corpus/corpus.yaml, and records the SDK's version.
# Usage: regenerate-pb.sh <PB-Compiler checkout at 0d73acbea185a2597357d53f7ce9acb44758ba76> <work directory>
set -eu
here=$(cd "$(dirname "$0")" && pwd)
checkout=$1
work=$2
test "$(git -C "$checkout" rev-parse HEAD)" = 0d73acbea185a2597357d53f7ce9acb44758ba76
mkdir -p "$work"
cp "$checkout/PowerBasic.Compiler/Numerics/Extended80.cs" "$checkout/PowerBasic.Compiler/Numerics/FloatRounding.cs" "$here/PbVectors.cs" "$work/"
cat > "$work/PbOracle.csproj" <<'PROJECT'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <NoWarn>CS1591</NoWarn>
  </PropertyGroup>
</Project>
PROJECT
dotnet build "$work/PbOracle.csproj" -c Release -o "$work/bin" > "$work/build.log"
dotnet "$work/bin/PbOracle.dll" > "$here/../pb.tsv"
echo "dotnet $(dotnet --version)" > "$here/versions.txt"
