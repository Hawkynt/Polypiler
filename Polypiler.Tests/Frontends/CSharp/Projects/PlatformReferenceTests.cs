using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Polypiler.Core.Frontends.CSharp;

namespace Polypiler.Tests.Frontends.CSharp.Projects;

/// <summary>
/// The types of .NET outside the core library (#5031): one a source names is refused where it is used, as the compiler
/// knows it, and what stands beside it is translated.
/// </summary>
[TestFixture]
public sealed class PlatformReferenceTests {

  private static ImportResult Import(string text, params string[] entries) => CSharpFrontend.Import([new CSharpSource("N.cs", text)], new CSharpImportOptions { Entries = entries });

  private static IEnumerable<string> Codes(ImportResult result) => result.Diagnostics.Select(diagnostic => diagnostic.Code);

  /// <summary>Test design 1 and 2: one type of every assembly, by the namespace it is written with.</summary>
  [TestCase("System.Numerics", "BigInteger v = BigInteger.One; return v.IsOne ? 1 : 0;")]
  [TestCase("System.Numerics", "var v = new Complex(1, 2); return (int)v.Real;")]
  [TestCase("System.Text.RegularExpressions", "return new Regex(\"a\").Match(\"a\").Length;")]
  [TestCase("System.Security.Cryptography", "return SHA256.HashData(new byte[1]).Length;")]
  [TestCase("System.Security.Cryptography", "using var v = Aes.Create(); v.Mode = CipherMode.ECB; return v.KeySize;")]
  [TestCase("System.Text.Json", "using var v = JsonDocument.Parse(\"1\"); return v.RootElement.GetInt32();")]
  [TestCase("System.Xml.Linq", "return XDocument.Parse(\"<a/>\").Root!.Name.LocalName.Length;")]
  [TestCase("System.Xml", "var v = new XmlDocument(); v.LoadXml(\"<a/>\"); return v.ChildNodes.Count;")]
  [TestCase("System.IO.Compression", "using var v = new DeflateStream(new System.IO.MemoryStream(), CompressionMode.Decompress); return v.ReadByte();")]
  [TestCase("System.IO.Compression", "using var v = new ZipArchive(new System.IO.MemoryStream()); return v.Entries.Count;")]
  [TestCase("System.IO.Compression", "using var v = new BrotliStream(new System.IO.MemoryStream(), CompressionMode.Decompress); return v.ReadByte();")]
  [TestCase("System.Drawing", "return new Rectangle(1, 2, 3, 4).Width;")]
  [TestCase("System.Text", "Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); return 1;")]
  [TestCase("System", "return new Uri(\"http://a/\").Port;")]
  [TestCase("System.Collections.ObjectModel", "return new ObservableCollection<int>().Count;")]
  [TestCase("System.ComponentModel", "return new PropertyChangedEventArgs(\"a\").PropertyName!.Length;")]
  [TestCase("System.Collections.Immutable", "return ImmutableArray.Create(1, 2).Length;")]
  [TestCase("System.Collections.Concurrent", "return new ConcurrentDictionary<int, int>().Count;")]
  [TestCase("System.Threading.Tasks", "Parallel.For(0, 1, i => { }); return 1;")]
  [TestCase("System.Diagnostics", "using var v = Process.GetCurrentProcess(); return v.Id;")]
  [TestCase("System.IO", "return (int)new DriveInfo(\"/\").TotalSize;")]
  [TestCase("System.Net", "return IPAddress.Parse(\"::1\").GetAddressBytes().Length;")]
  [TestCase("System.Net.Http", "using var v = new HttpClient(); return 1;")]
  [TestCase("System.Buffers", "var v = new ArrayBufferWriter<byte>(); return v.WrittenCount;")]
  [TestCase("System.Formats.Asn1", "return (int)new AsnReader(new byte[2], AsnEncodingRules.DER).RuleSet;")]
  [TestCase("System.Runtime.InteropServices.JavaScript", "return new JSException(\"a\").Message.Length;")]
  [TestCase("Microsoft.Win32", "return Registry.CurrentUser.SubKeyCount;")]
  [TestCase("System.Security.Principal", "return WindowsIdentity.GetCurrent().Name.Length;")]
  [TestCase("System.Security.AccessControl", "return new FileSecurity().AreAccessRulesProtected ? 1 : 0;")]
  public void ATypeOfNet_IsRefusedWhereItIsUsed(string space, string body) {
    var text = $"using {space}; public static class N {{ public static int F() {{ {body} }} public static int G(int x) => x + 1; }}";
    Assert.Multiple(() => {
      Assert.That(Codes(Import(text)), Is.Not.Empty.And.All.EqualTo("PLY1002"), string.Join('\n', Import(text).Diagnostics.Select(diagnostic => diagnostic.Message)));
      Assert.That(Codes(Import(text, "N.G")), Is.Empty);
      Assert.That(Import(text, "N.G").Module!.Functions.Select(function => function.Name), Is.EqualTo(new[] { "G" }));
    });
  }

  /// <summary>Test design 1: a type written with its namespace is found as one written with a using is.</summary>
  [Test]
  public void AQualifiedName_IsFoundToo()
    => Assert.That(Codes(Import("public static class N { public static int F(System.Numerics.BigInteger v) => v.IsOne ? 1 : 0; }")), Is.Not.Empty.And.All.EqualTo("PLY1002"));

  /// <summary>Test design 3: what no assembly has is an error of the compiler, also in a namespace that is known.</summary>
  [TestCase("using System.Nowhere;", "return 1;")]
  [TestCase("using System.Numerics;", "return BigInt.One;")]
  public void ANameOfNoAssembly_IsACompilerError(string head, string body)
    => Assert.That(Codes(Import($"{head} public static class N {{ public static int F() {{ {body} }} }}")), Is.Not.Empty.And.All.EqualTo("PLY1000"));

  /// <summary>Test design 4: a class of the source is the one it names, whatever .NET has under that name.</summary>
  [TestCase("Process")]
  [TestCase("Regex")]
  [TestCase("BigInteger")]
  public void AClassOfTheSource_HidesTheOneOfNet(string name)
    => Assert.That(Codes(Import($"using System.Diagnostics; using System.Numerics; using System.Text.RegularExpressions; namespace P; public static class N {{ public static int F() => {name}.One(); }} public static class {name} {{ public static int One() => 1; }}")), Is.Empty);

  /// <summary>Test design 5: the part of a [GeneratedRegex] method is the generator's, so its absence is no error of the source.</summary>
  [Test]
  public void AGeneratedRegex_IsRefusedByName() {
    const string text = "using System.Text.RegularExpressions; public static partial class N { [GeneratedRegex(\"a\")] private static partial Regex A(); public static int F() => A().Match(\"a\").Length; public static int G(int x) => x + 1; }";
    Assert.Multiple(() => {
      Assert.That(Codes(Import(text)), Is.Not.Empty.And.All.EqualTo("PLY1002"));
      Assert.That(Codes(Import(text, "N.G")), Is.Empty);
    });
  }

  /// <summary>Test design 6: a publish trims an assembly nothing roots, and its types are then unknown to the release alone.</summary>
  [Test]
  public void TheRelease_KeepsEveryAssemblyTheImportReferences()
    => Assert.That(XDocument.Load(CommandLineProject()).Descendants("TrimmerRootAssembly").Select(root => root.Attribute("Include")!.Value), Is.EquivalentTo(PlatformReferences.Assemblies));

  /// <summary>
  /// Test design 1: no base type and no signature of a referenced assembly names a type the compiler does not know,
  /// whichever part a source names: a use of such a member would be an error of the compiler again.
  /// </summary>
  [TestCaseSource(nameof(Words))]
  public void APart_ComesWithEveryTypeItsMembersName(string word) {
    var compilation = CSharpCompilation.Create("Part", references: PlatformReferences.Of([word], []));
    var unknown = new SortedSet<string>();
    var open = new Stack<INamespaceOrTypeSymbol>(compilation.SourceModule.ReferencedAssemblySymbols.Select(assembly => assembly.GlobalNamespace));
    while (open.TryPop(out var place)) {
      foreach (var inner in place.GetMembers().OfType<INamespaceOrTypeSymbol>().Where(inner => inner is INamespaceSymbol || IsVisible(inner)))
        open.Push(inner);
      if (place is INamedTypeSymbol type)
        foreach (var named in type.Interfaces.Append(type.BaseType).Concat(type.GetMembers().Where(IsVisible).SelectMany(Named)))
          if (Innermost(named) is IErrorTypeSymbol error)
            unknown.Add($"{error} of {type}");
    }

    Assert.That(unknown, Is.Empty);
  }

  private static IEnumerable<string> Words => PlatformReferences.Words;

  private static bool IsVisible(ISymbol symbol) => symbol.DeclaredAccessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal;

  private static IEnumerable<ITypeSymbol> Named(ISymbol member) => member switch {
    IMethodSymbol method => method.Parameters.Select(parameter => parameter.Type).Append(method.ReturnType),
    IFieldSymbol field => [field.Type],
    _ => []
  };

  /// <summary>The type an array or a pointer is made of, or the first argument of a generic type that is unknown.</summary>
  private static ITypeSymbol? Innermost(ITypeSymbol? type) => type switch {
    IArrayTypeSymbol array => Innermost(array.ElementType),
    IPointerTypeSymbol pointer => Innermost(pointer.PointedAtType),
    INamedTypeSymbol { TypeKind: not TypeKind.Error } named => named.TypeArguments.Select(Innermost).FirstOrDefault(argument => argument is IErrorTypeSymbol) ?? named,
    _ => type
  };

  /// <summary>What a source does not name is not read: the sources without such a type are compiled as they were.</summary>
  [Test]
  public void ASourceThatNamesNone_HasTheCoreLibraryAndTheCollections()
    => Assert.That(PlatformReferences.Of(["public static class N { public static int F(int x) => x; }"], []), Has.Count.EqualTo(2));

  private static string CommandLineProject([CallerFilePath] string source = "") {
    var folder = new DirectoryInfo(Path.GetDirectoryName(source)!);
    while (!File.Exists(Path.Combine(folder.FullName, "Polypiler.slnx")))
      folder = folder.Parent!;
    return Path.Combine(folder.FullName, "Polypiler.Cli", "Polypiler.Cli.csproj");
  }

}
