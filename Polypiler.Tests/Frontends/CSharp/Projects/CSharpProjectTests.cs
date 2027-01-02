using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Frontends.CSharp;

namespace Polypiler.Tests.Frontends.CSharp.Projects;

/// <summary>
/// A project read without MSBuild (#4570). The lists and symbols expected here are those
/// <c>dotnet msbuild -getItem:Compile</c> and <c>-getProperty:DefineConstants</c> of SDK 10.0.404 give for the
/// same files; <c>CSharpProjectOracleTests</c> asks it again where there is an SDK.
/// </summary>
[TestFixture]
public sealed class CSharpProjectTests {

  private string _directory = "";

  [SetUp]
  public void CreateDirectory() => this._directory = Directory.CreateTempSubdirectory("polypiler-project-").FullName;

  [TearDown]
  public void DeleteDirectory() => Directory.Delete(this._directory, true);

  private void Write(string path, string text = "") {
    var full = Path.Combine(this._directory, path);
    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
    File.WriteAllText(full, text);
  }

  private string NameOf(string path) => Path.GetRelativePath(this._directory, path).Replace('\\', '/');

  private static string Project(string body, string framework = "<TargetFramework>net10.0</TargetFramework>")
    => $"<Project Sdk=\"Microsoft.NET.Sdk\">\n<PropertyGroup>{framework}</PropertyGroup>\n{body}\n</Project>";

  private CSharpProjectResult Read(string path) => CSharpProject.Read(Path.Combine(this._directory, path), this.NameOf);

  private CSharpProject Reads(string path) {
    var (project, diagnostic) = this.Read(path);
    Assert.That(diagnostic?.ToString(), Is.Null);
    return project!;
  }

  private string[] Files(CSharpProject project) => [.. project.Sources.Select(source => this.NameOf(source.Path)).Order(StringComparer.Ordinal)];

  private void Refuses(string path, string code, string message, string place) {
    var (project, diagnostic) = this.Read(path);
    Assert.That(project, Is.Null);
    Assert.That($"{diagnostic!.Code} {diagnostic.Message} {diagnostic.File}:{diagnostic.Line}", Is.EqualTo($"{code} {message} {place}"));
  }

  /// <summary>Test design 3: the default globs, and what Include, Exclude and Remove make of them.</summary>
  [TestCase("", ".I.cs A.cs Lib/H.cs Lib/H.g.cs b.cs sub/C.cs sub/obj/D.cs")]
  [TestCase("<ItemGroup><Compile Remove=\"a.cs;LIB/**\"/></ItemGroup>", ".I.cs b.cs sub/C.cs sub/obj/D.cs")]
  [TestCase("<ItemGroup><Compile Remove=\"Lib\\*.g.cs\"/><Compile Include=\"..\\q\\?.cs\"/></ItemGroup>", "../q/Q.cs .I.cs A.cs Lib/H.cs b.cs sub/C.cs sub/obj/D.cs")]
  [TestCase("<PropertyGroup><EnableDefaultItems>false</EnableDefaultItems></PropertyGroup><ItemGroup><Compile Include=\"**/*.cs\" Exclude=\"sub/**;bin/**\"/></ItemGroup>", ".I.cs .hid/G.cs A.cs Lib/H.cs Lib/H.g.cs b.cs obj/E.cs")]
  [TestCase("<PropertyGroup><EnableDefaultCompileItems>false</EnableDefaultCompileItems></PropertyGroup><ItemGroup><Compile Include=\"A.cs;./sub/../b.cs\"/><Compile Update=\"A.cs\" Link=\"x\"/></ItemGroup>", "A.cs b.cs")]
  [TestCase("<PropertyGroup><DefaultItemExcludes>$(DefaultItemExcludes);Lib/**</DefaultItemExcludes></PropertyGroup><ItemGroup><Compile Include=\"l*/h.*;none/*.cs\"/></ItemGroup>", ".I.cs A.cs Lib/H.cs Lib/H.g.cs b.cs sub/C.cs sub/obj/D.cs")]
  [TestCase("<PropertyGroup><BaseIntermediateOutputPath>sub/obj</BaseIntermediateOutputPath></PropertyGroup>", ".I.cs A.cs Lib/H.cs Lib/H.g.cs b.cs obj/E.cs sub/C.cs")]
  [TestCase("<ItemGroup Condition=\"'$(Late)' == 'x'\"><Compile Remove=\"**/H*.cs\"/></ItemGroup><PropertyGroup><Late>x</Late></PropertyGroup>", ".I.cs A.cs b.cs sub/C.cs sub/obj/D.cs")]
  [TestCase("<Target Name=\"T\" Condition=\"Exists('x')\"><ItemGroup><Compile Remove=\"A.cs\"/></ItemGroup></Target>", ".I.cs A.cs Lib/H.cs Lib/H.g.cs b.cs sub/C.cs sub/obj/D.cs")]
  public void TheFiles_AreThoseOfMsBuild(string body, string files) {
    foreach (var file in new[] { "A.cs", "b.cs", "sub/C.cs", "sub/obj/D.cs", "obj/E.cs", "bin/F.cs", ".hid/G.cs", "Lib/H.cs", "Lib/H.g.cs", ".I.cs", "../q/Q.cs", "A.txt" })
      this.Write("p/" + file);
    this.Write("p/P.csproj", Project(body));
    Assert.That(this.Files(this.Reads("p/P.csproj")), Is.EqualTo(files.Split(' ').Select(file => file.StartsWith("../", StringComparison.Ordinal) ? file[3..] : "p/" + file).Order(StringComparer.Ordinal)));
  }

  private const string Core = "NETCOREAPP1_0_OR_GREATER NETCOREAPP1_1_OR_GREATER NETCOREAPP2_0_OR_GREATER NETCOREAPP2_1_OR_GREATER NETCOREAPP2_2_OR_GREATER NETCOREAPP3_0_OR_GREATER NETCOREAPP3_1_OR_GREATER";

  /// <summary>The symbols the SDK defines, and the language version it gives, by the framework.</summary>
  [TestCase("net10.0", "", "14.0", "TRACE RELEASE NET NET10_0 NETCOREAPP NET5_0_OR_GREATER NET6_0_OR_GREATER NET7_0_OR_GREATER NET8_0_OR_GREATER NET9_0_OR_GREATER NET10_0_OR_GREATER " + Core)]
  [TestCase("net8.0", "<DefineConstants>FOO;BAR</DefineConstants>", "12.0", "FOO BAR RELEASE NET NET8_0 NETCOREAPP NET5_0_OR_GREATER NET6_0_OR_GREATER NET7_0_OR_GREATER NET8_0_OR_GREATER " + Core)]
  [TestCase("netcoreapp3.1", "", "8.0", "TRACE RELEASE NETCOREAPP NETCOREAPP3_1 " + Core)]
  [TestCase("netcoreapp1.0", "", "7.3", "TRACE RELEASE NETCOREAPP NETCOREAPP1_0 NETCOREAPP1_0_OR_GREATER")]
  [TestCase("netstandard2.0", "<DefineConstants>$(DefineConstants);FOO</DefineConstants>", "7.3", "TRACE FOO RELEASE NETSTANDARD NETSTANDARD2_0 NETSTANDARD1_0_OR_GREATER NETSTANDARD1_1_OR_GREATER NETSTANDARD1_2_OR_GREATER NETSTANDARD1_3_OR_GREATER NETSTANDARD1_4_OR_GREATER NETSTANDARD1_5_OR_GREATER NETSTANDARD1_6_OR_GREATER NETSTANDARD2_0_OR_GREATER")]
  [TestCase("net48", "", "7.3", "TRACE RELEASE NETFRAMEWORK NET48 NET20_OR_GREATER NET30_OR_GREATER NET35_OR_GREATER NET40_OR_GREATER NET45_OR_GREATER NET451_OR_GREATER NET452_OR_GREATER NET46_OR_GREATER NET461_OR_GREATER NET462_OR_GREATER NET47_OR_GREATER NET471_OR_GREATER NET472_OR_GREATER NET48_OR_GREATER")]
  [TestCase("net10.0", "<DisableImplicitFrameworkDefines>true</DisableImplicitFrameworkDefines><LangVersion>preview</LangVersion>", "preview", "TRACE RELEASE")]
  public void TheSymbols_AreThoseOfTheSdk(string framework, string properties, string version, string symbols) {
    this.Write("A.cs");
    this.Write("P.csproj", Project($"<PropertyGroup>{properties}</PropertyGroup>", $"<TargetFramework>{framework}</TargetFramework>"));
    var project = this.Reads("P.csproj");
    Assert.That(project.Sources.Single().Symbols, Is.EqualTo(symbols.Split(' ')));
    Assert.That(project.Options.LanguageVersion, Is.EqualTo(version));
  }

  /// <summary>Of several frameworks the one nearest to .NET 10 is read; one that is given wins over the list.</summary>
  [TestCase("<TargetFrameworks>netstandard2.0;net8.0;net48</TargetFrameworks>", "NET8_0")]
  [TestCase("<TargetFrameworks>netstandard2.1;net10.0-windows</TargetFrameworks>", "NETSTANDARD2_1")]
  [TestCase("<TargetFrameworks>net8.0</TargetFrameworks><TargetFramework>net9.0</TargetFramework>", "NET9_0")]
  public void OfSeveralFrameworks_TheNearestIsTaken(string frameworks, string symbol) {
    this.Write("A.cs");
    this.Write("P.csproj", Project("<PropertyGroup Condition=\"'$(TargetFramework)' == ''\"><DefineConstants>NONE</DefineConstants></PropertyGroup>", frameworks));
    Assert.That(this.Reads("P.csproj").Sources.Single().Symbols, Does.Contain(symbol).And.Not.Contain("NONE"));
  }

  [Test]
  public void TheProperties_ReachTheOptions() {
    this.Write("A.cs");
    this.Write("P.csproj", Project("<PropertyGroup><AllowUnsafeBlocks>true</AllowUnsafeBlocks><CheckForOverflowUnderflow>True</CheckForOverflowUnderflow><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>"
      + "<ItemGroup><Using Remove=\"System.Net.Http\"/><Using Include=\"System.Text;System.IO\"/><Using Include=\"System.Math\" Static=\"true\"/><Using Include=\"System.Int32\" Alias=\"N\"/>"
      + "<PackageReference Include=\"Zed\" Version=\"1\"/><PackageReference Include=\"A.B;C\"/><PackageReference Remove=\"c\"/></ItemGroup>"));
    var options = this.Reads("P.csproj").Options;
    Assert.That((options.AllowUnsafe, options.CheckedByDefault), Is.EqualTo((true, true)));
    Assert.That(options.Usings, Is.EqualTo(new[] { "global::System", "global::System.Collections.Generic", "global::System.IO", "global::System.Linq", "global::System.Threading", "global::System.Threading.Tasks", "global::System.Text", "static global::System.Math", "N = global::System.Int32" }));
    Assert.That(options.Packages, Is.EqualTo(new[] { "A.B", "Zed" }));
  }

  [TestCase("net10.0", "true", 7)]
  [TestCase("net48", "enable", 6)]
  [TestCase("net10.0", "disable", 0)]
  public void TheImplicitUsings_DependOnTheFramework(string framework, string value, int count) {
    this.Write("A.cs");
    this.Write("P.csproj", Project($"<PropertyGroup><ImplicitUsings>{value}</ImplicitUsings></PropertyGroup>", $"<TargetFramework>{framework}</TargetFramework>"));
    var options = this.Reads("P.csproj").Options;
    Assert.That(options.Usings, Has.Count.EqualTo(count));
    Assert.That((options.AllowUnsafe, options.CheckedByDefault), Is.EqualTo((false, false)));
  }

  /// <summary>The nearest files above the project give their properties, before and after those of the project; an import is followed.</summary>
  [Test]
  public void TheFilesAbove_AreRead() {
    this.Write("Directory.Build.props", "<Project><PropertyGroup><DefineConstants>FAR</DefineConstants></PropertyGroup></Project>");
    this.Write("s/Directory.Build.props", "<Project><Import Project=\"$(MSBuildThisFileDirectory)extra/x.props\"/><PropertyGroup><DefineConstants>$(DefineConstants);$(MSBuildProjectName)</DefineConstants><Configuration>Debug</Configuration></PropertyGroup></Project>");
    this.Write("s/extra/x.props", "<Project><PropertyGroup><DefineConstants>X;$(MSBuildThisFileName);$(Configuration)</DefineConstants></PropertyGroup></Project>");
    this.Write("s/Directory.Build.targets", "<Project><ImportGroup Condition=\"'$(TargetFrameworkIdentifier)' == '.NETCoreApp'\"><Import Project=\"extra\\y.targets\"/><Import Project=\"no\" Condition=\"'a' == 'b'\"/></ImportGroup><ImportGroup Condition=\"'a' == 'b'\"><Import Project=\"no\"/></ImportGroup></Project>");
    this.Write("s/extra/y.targets", "<Project><ItemGroup><Compile Remove=\"B.cs\"/></ItemGroup></Project>");
    this.Write("s/p/A.cs");
    this.Write("s/p/B.cs");
    this.Write("s/p/P.csproj", Project("<PropertyGroup><Platform>x</Platform></PropertyGroup>"));
    var project = this.Reads("s/p/P.csproj");
    Assert.That(this.Files(project), Is.EqualTo(new[] { "s/p/A.cs" }));
    Assert.That(project.Sources[0].Symbols.Take(5), Is.EqualTo(new[] { "X", "x", "Release", "P", "TRACE" }));
    Assert.That(project.ProjectFiles.Select(this.NameOf), Is.EquivalentTo(new[] { "s/p/P.csproj", "s/Directory.Build.props", "s/extra/x.props", "s/Directory.Build.targets", "s/extra/y.targets" }));
  }

  [TestCase("MSBuildProjectFile", "P.csproj")]
  [TestCase("MSBuildProjectExtension", ".csproj")]
  [TestCase("MSBuildThisFile", "P.csproj")]
  public void TheNamesOfTheFile_AreKnown(string property, string value) {
    this.Write("A.cs");
    this.Write("P.csproj", Project($"<PropertyGroup Condition=\"'$({property})' == '{value}' and '$(MSBuildProjectFullPath)' == '$(MSBuildProjectDirectory)/P.csproj' and '$(MSBuildThisFileFullPath)' == '$(MSBuildProjectFullPath)'\"><DefineConstants>YES</DefineConstants></PropertyGroup>"));
    if (Path.DirectorySeparatorChar == '/')
      Assert.That(this.Reads("P.csproj").Sources[0].Symbols, Does.Contain("YES"));
  }

  /// <summary>Test design 2: references in a circle, each project read once, and references for no types not at all.</summary>
  [Test]
  public void References_AreFollowedOnce() {
    this.Write("a/A.cs");
    this.Write("b/B.cs");
    this.Write("c/C.cs");
    this.Write("a/A.csproj", Project("<PropertyGroup><AllowUnsafeBlocks>true</AllowUnsafeBlocks></PropertyGroup><ItemGroup><ProjectReference Include=\"..\\b\\B.csproj\"/><ProjectReference Include=\"../gen/G.csproj\" OutputItemType=\"Analyzer\"/>"
      + "<ProjectReference Include=\"../gen/H.csproj\"><ReferenceOutputAssembly>false</ReferenceOutputAssembly></ProjectReference><ProjectReference Include=\"../gone/G.csproj\"/><ProjectReference Remove=\"../gone/G.csproj\"/></ItemGroup>"));
    this.Write("b/B.csproj", Project("<ItemGroup><ProjectReference Include=\"../c/*.csproj\"/><Compile Include=\"../a/A.cs\"/></ItemGroup>"));
    this.Write("c/C.csproj", Project("<ItemGroup><ProjectReference Include=\"../a/A.csproj\"/></ItemGroup>"));
    var project = this.Reads("a/A.csproj");
    Assert.That(this.Files(project), Is.EqualTo(new[] { "a/A.cs", "b/B.cs", "c/C.cs" }));
    Assert.That(project.ProjectFiles.Select(this.NameOf), Is.EqualTo(new[] { "a/A.csproj", "b/B.csproj", "c/C.csproj" }));
    Assert.That(project.Options.AllowUnsafe, Is.True);
  }

  /// <summary>Test design 2 and 4: what is not there.</summary>
  [TestCase("", "the project has no C# file", 0, false)]
  [TestCase("<ItemGroup><ProjectReference Include=\"../b/B.csproj\"/></ItemGroup>", "the referenced project '../b/B.csproj' is not there", 3, true)]
  [TestCase("<ItemGroup><Compile Include=\"no.cs\"/></ItemGroup>", "the source file 'no.cs' is not there", 3, true)]
  [TestCase("<Import Project=\"no.props\"/>", "the imported file 'no.props' is not there", 3, true)]
  public void WhatIsMissing_IsNamed(string body, string message, int line, bool hasFile) {
    if (hasFile)
      this.Write("A.cs");
    this.Write("P.csproj", Project(body));
    this.Refuses("P.csproj", "PLY1006", message, $"P.csproj:{line}");
  }

  /// <summary>Test design 4: what is not understood is refused by name, and nothing is half read.</summary>
  [TestCase("<PropertyGroup Condition=\"$([System.IO.File]::Exists('x'))\"/>", "the condition \"$([System.IO.File]::Exists('x'))\"", 3)]
  [TestCase("<ItemGroup Condition=\"Exists('x')\"/>", "the condition \"Exists('x')\"", 3)]
  [TestCase("<PropertyGroup><X Condition=\"'$(OS)' == 'Unix'\">1</X></PropertyGroup>", "the condition \"'$(OS)' == 'Unix'\"", 3)]
  [TestCase("<PropertyGroup><X Condition=\"'$(MSBuildVersion)' == ''\">1</X></PropertyGroup>", "the condition \"'$(MSBuildVersion)' == ''\"", 3)]
  [TestCase("<Choose/>", "the element 'Choose'", 3)]
  [TestCase("<Import Project=\"Sdk.props\" Sdk=\"Other\"/>", "an import of the SDK 'Other'", 3)]
  [TestCase("<Import Project=\"$([MSBuild]::GetPathOfFileAbove('x'))\"/>", "$([MSBuild]::GetPathOfFileAbove('x')) in the Project of 'Import'", 3)]
  [TestCase("<Import Project=\"P.csproj\"/>", "imports in a circle", 0)]
  [TestCase("<ItemGroup><Compile Include=\"@(Other)\"/></ItemGroup>", "@(Other) in the Include of 'Compile'", 3)]
  [TestCase("<ItemGroup><Using Include=\"System\" Alias=\"$(A.B)\"/></ItemGroup>", "$(A.B) in the Alias of 'Using'", 3)]
  [TestCase("<PropertyGroup><LangVersion>$([X]::Y())</LangVersion></PropertyGroup>", "the property 'LangVersion', whose value is $([X]::Y())", 0)]
  [TestCase("<PropertyGroup><LangVersion>99</LangVersion></PropertyGroup>", "the language version '99'", 0)]
  [TestCase("<PropertyGroup><DefineConstants><A/></DefineConstants></PropertyGroup>", "the property 'DefineConstants', whose value is DefineConstants", 0)]
  [TestCase("<PropertyGroup><TargetFramework>net10.0-windows</TargetFramework></PropertyGroup>", "the target framework 'net10.0-windows'", 0)]
  [TestCase("<PropertyGroup><TargetFramework/></PropertyGroup>", "the target framework ''", 0)]
  [TestCase("<PropertyGroup><TargetFramework/><TargetFrameworks>a;net10.0-ios</TargetFrameworks></PropertyGroup>", "none of the target frameworks 'a;net10.0-ios' is one this import knows", 0)]
  [TestCase("<ItemGroup><ProjectReference Include=\"b.vbproj\"/></ItemGroup>", "a reference to 'b.vbproj', which is no C# project", 3)]
  public void WhatIsNotUnderstood_IsRefusedByName(string body, string what, int line) {
    this.Write("A.cs");
    this.Write("P.csproj", Project(body));
    this.Refuses("P.csproj", "PLY1005", "not understood in a C# project: " + what, $"P.csproj:{line}");
  }

  /// <summary>A value nobody can evaluate does no harm where nothing depends on it.</summary>
  [Test]
  public void WhatNothingDependsOn_IsNoMatter() {
    this.Write("A.cs");
    this.Write("P.csproj", Project("<PropertyGroup><Version>$([System.DateTime]::Now)</Version><Info>$(Version)</Info></PropertyGroup><ItemGroup><None Include=\"@(X)\" Condition=\"Exists('x')\"/></ItemGroup>"));
    Assert.That(this.Files(this.Reads("P.csproj")), Is.EqualTo(new[] { "A.cs" }));
  }

  [TestCase("<Project><PropertyGroup/></Project>", "a project without 'Sdk=\"Microsoft.NET.Sdk\"'", 1)]
  [TestCase("<Project Sdk=\"Microsoft.NET.Sdk.Web\"/>", "the SDK 'Microsoft.NET.Sdk.Web'", 1)]
  public void AnotherSdk_IsRefused(string text, string what, int line) {
    this.Write("P.csproj", text);
    this.Refuses("P.csproj", "PLY1005", "not understood in a C# project: " + what, $"P.csproj:{line}");
  }

  /// <summary>A file that is no XML, or has a document type, is refused and not expanded.</summary>
  [TestCase("<Project")]
  [TestCase("<!DOCTYPE p [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><Project Sdk=\"Microsoft.NET.Sdk\">&e;</Project>")]
  public void NoXml_IsRefused(string text) {
    this.Write("P.csproj", text);
    var (project, diagnostic) = this.Read("P.csproj");
    Assert.That(project, Is.Null);
    Assert.That((diagnostic!.Code, diagnostic.File, diagnostic.ExitCode), Is.EqualTo(("PLY1005", "P.csproj", ExitCode.UnsupportedConstruct)));
    Assert.That(diagnostic.Message, Does.StartWith("the project file is no XML: "));
  }

  /// <summary>One compilation has one language version and one default for overflow.</summary>
  [TestCase("<LangVersion>12</LangVersion>", "projects of two language versions, 12 and 14.0 in 'a/A.csproj'")]
  [TestCase("<CheckForOverflowUnderflow>true</CheckForOverflowUnderflow>", "CheckForOverflowUnderflow, which is not the same in 'a/A.csproj'")]
  public void ProjectsThatDiffer_AreRefused(string property, string what) {
    this.Write("a/A.cs");
    this.Write("b/B.cs");
    this.Write("a/A.csproj", Project("<ItemGroup><ProjectReference Include=\"../b/B.csproj\"/></ItemGroup>"));
    this.Write("b/B.csproj", Project($"<PropertyGroup>{property}</PropertyGroup>"));
    this.Refuses("a/A.csproj", "PLY1005", "not understood in a C# project: " + what, "b/B.csproj:0");
  }

  [Test]
  public void TheSameVersionByAnotherName_IsTheSame() {
    this.Write("a/A.cs");
    this.Write("a/A.csproj", Project("<ItemGroup><ProjectReference Include=\"../b/B.csproj\"/></ItemGroup>"));
    this.Write("b/B.csproj", Project("<PropertyGroup><LangVersion>latest</LangVersion></PropertyGroup>"));
    Assert.That(this.Files(this.Reads("a/A.csproj")), Is.EqualTo(new[] { "a/A.cs" }));
    Assert.That(() => CSharpProject.Read(null!, this.NameOf), Throws.ArgumentNullException);
    Assert.That(() => CSharpProject.Read("x", null!), Throws.ArgumentNullException);
  }

}
