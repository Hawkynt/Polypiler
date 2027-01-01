using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Tests.Acceptance.Support;
using Polypiler.Tests.Support;

namespace Polypiler.Tests.Acceptance.Infra;

/// <summary>A project read without MSBuild (#4570), against what MSBuild itself lists for the same files.</summary>
[TestFixture]
[Category("EndToEnd")]
public sealed class CSharpProjectOracleTests {

  private static JsonElement MsBuild(string project, params string[] arguments) {
    var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet") {
      WorkingDirectory = Path.GetDirectoryName(project)!, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
    };
    foreach (var argument in new[] { "msbuild", project, "-nologo", "-p:Configuration=Release" }.Concat(arguments))
      start.ArgumentList.Add(argument);

    // The test host's own SDK variables would send the project to another MSBuild.
    foreach (var name in start.Environment.Keys.Where(name => name.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)).ToList())
      start.Environment.Remove(name);

    var run = ChildProcess.Run(start);
    Assert.That(run.ExitCode, Is.Zero, run.Stdout + run.Stderr);
    return JsonDocument.Parse(run.Stdout).RootElement;
  }

  /// <summary>Test design 3: the default globs, Include, Exclude and Remove, properties from above, the usings and the symbols.</summary>
  [Layer("core")]
  [TestCase("net10.0", "")]
  [TestCase("net8.0", "<PropertyGroup><ImplicitUsings>enable</ImplicitUsings><DefineConstants>$(DefineConstants);X</DefineConstants></PropertyGroup><ItemGroup><Using Remove=\"System.IO\"/><Using Include=\"System.Text\"/><Compile Remove=\"a.cs;LIB\\**\"/><Compile Include=\"../q/?.cs\"/></ItemGroup>")]
  [TestCase("netstandard2.0", "<PropertyGroup Condition=\"'1.0' == '1' and ('$(Above)' == 'YES' or Exists('x'))\"><EnableDefaultCompileItems>false</EnableDefaultCompileItems></PropertyGroup><ItemGroup><Compile Include=\"**/*.cs\" Exclude=\"sub/**;$(Above)/*\"/><Compile Include=\"sub/../sub/C.cs\"/></ItemGroup>")]
  public void AProject_IsReadAsMsBuildReadsIt(string framework, string body) {
    var directory = Directory.CreateTempSubdirectory("polypiler-msbuild-").FullName;
    try {
      foreach (var file in new[] { "A.cs", "b.cs", "sub/C.cs", "sub/obj/D.cs", "obj/E.cs", "bin/F.cs", ".hid/G.cs", "Lib/H.cs", ".I.cs", "yes/J.cs", "../q/Q.cs" }) {
        var path = Path.GetFullPath(Path.Combine(directory, "p", file));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
      }

      File.WriteAllText(Path.Combine(directory, "Directory.Build.props"), "<Project><PropertyGroup><Above>yes</Above></PropertyGroup></Project>");
      var project = Path.Combine(directory, "p", "P.csproj");
      File.WriteAllText(project, $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>{framework}</TargetFramework></PropertyGroup>{body}</Project>");

      var read = CSharpProject.Read(project, path => path).Project!;
      var items = MsBuild(project, "-getItem:Compile", "-getItem:Using").GetProperty("Items");
      Assert.That(read.Sources.Select(source => source.Path), Is.EquivalentTo(items.GetProperty("Compile").EnumerateArray().Select(item => item.GetProperty("FullPath").GetString()).Distinct()));
      Assert.That(read.Options.Usings, Is.EqualTo(items.GetProperty("Using").EnumerateArray().Select(item => "global::" + item.GetProperty("Identity").GetString())));
      var properties = MsBuild(project, "-t:AddImplicitDefineConstants", "-getProperty:DefineConstants", "-getProperty:LangVersion").GetProperty("Properties");
      Assert.That(read.Sources[0].Symbols, Is.EqualTo(properties.GetProperty("DefineConstants").GetString()!.Split(';')));
      Assert.That(read.Options.LanguageVersion, Is.EqualTo(properties.GetProperty("LangVersion").GetString()));
    } finally {
      Directory.Delete(directory, true);
    }
  }

  /// <summary>Test design 1: the files of the core of CompressionWorkbench, without those of the projects it references.</summary>
  [Test, Layer("corpus")]
  public void TheCoreProject_HasTheFilesMsBuildLists() {
    var project = CorpusFixture.Open("cwb.project.core");
    var folder = Path.GetDirectoryName(project)! + Path.DirectorySeparatorChar;
    var listed = MsBuild(project, "-getItem:Compile").GetProperty("Items").GetProperty("Compile").EnumerateArray().Select(item => item.GetProperty("FullPath").GetString());
    Assert.That(CSharpProject.Read(project, path => path).Project!.Sources.Select(source => source.Path).Where(path => path.StartsWith(folder, StringComparison.Ordinal)), Is.EquivalentTo(listed));
  }

}
