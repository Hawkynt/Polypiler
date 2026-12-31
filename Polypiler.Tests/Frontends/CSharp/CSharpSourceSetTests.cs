using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Several files as one import (#4568): what they compute, against the C# compiler's build of the same files,
/// and that neither their order nor the system's path separator changes the module.
/// </summary>
[TestFixture]
public sealed class CSharpSourceSetTests {

  private static readonly CSharpImportOptions _implicit = new() { ImplicitUsings = true };

  private static readonly Lazy<MetadataReference[]> _runtime = new(() => [.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(System.IO.Path.PathSeparator)
    .Where(path => System.IO.Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal)).Select(path => MetadataReference.CreateFromFile(path))]);

  /// <summary>The files named A.cs, B.cs and so on.</summary>
  private static CSharpSource[] Files(params string[] texts) => [.. texts.Select((text, index) => new CSharpSource($"{(char)('A' + index)}.cs", text))];

  private static IEnumerable<string> Reasons(ImportResult result) => result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message} {diagnostic.File}:{diagnostic.Line}:{diagnostic.Column}");

  /// <summary>What the C# compiler makes of the files in the order given; the usings of the SDK are what its own targets write.</summary>
  private static MethodInfo Built(IEnumerable<CSharpSource> files, bool implicitUsings, string type, string method) {
    var texts = files.Select(file => file.Text).ToList();
    if (implicitUsings)
      texts.Add("global using System; global using System.Collections.Generic; global using System.IO; global using System.Linq; global using System.Net.Http; global using System.Threading; global using System.Threading.Tasks;");
    using var image = new System.IO.MemoryStream();
    var built = CSharpCompilation.Create("Set" + Guid.NewGuid().ToString("N"), texts.Select(text => CSharpSyntaxTree.ParseText(text)), _runtime.Value, new(OutputKind.DynamicallyLinkedLibrary)).Emit(image);
    Assert.That(built.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty);
    return Assembly.Load(image.ToArray()).GetExportedTypes().Single(exported => exported.Name == type).GetMethod(method)!;
  }

  /// <summary>The module agrees with .NET, and is the same byte for byte with the files turned round.</summary>
  private static IrModule Agrees(CSharpSource[] files, bool implicitUsings = false) {
    var options = new CSharpImportOptions { ImplicitUsings = implicitUsings };
    var result = CSharpFrontend.Import(files, options);
    Assert.That(Reasons(result), Is.Empty);
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    Assert.That(IrModuleFormat.Write(CSharpFrontend.Import([.. files.Reverse()], options).Module!), Is.EqualTo(IrModuleFormat.Write(result.Module!)));
    var original = Built(files, implicitUsings, result.Module!.Name, "F");
    foreach (var n in new[] { 0, 1, 7, -3 }) {
      var call = new PrototypeCall("F", [n]);
      Assert.That(PrototypeFixture.InterpretedOutcome(result.Module, call), Is.EqualTo(PrototypeFixture.InvokedOutcome(original, call)), call.ToString());
    }

    return result.Module;
  }

  /// <summary>Test design 1 and 3: what a file finds in the others.</summary>
  [TestCase("public static class C { public static int F(int n) => D.N + n; }", "public static class D { public const int N = 7; }", TestName = "a constant")]
  [TestCase("namespace P; public static class C { public static int F(int n) => (int)L.Fast + n; }", "namespace P; public enum L { None, Fast = 3 }", TestName = "an enum of the same namespace")]
  [TestCase("public static class C { public static int F(int n) => new Q.G(n).V; }", "namespace Q; public class G(int v) { public int V => v * 2; }", TestName = "a class of another namespace")]
  [TestCase("public static partial class C { public static int F(int n) => G(n) + s_t[1]; }", "public static partial class C { private static readonly int[] s_t = [1, 2]; private static int G(int n) => n * 3; }", TestName = "the other part of a class")]
  [TestCase("public static class C { public static int F(int n) => Math.Max(n, 2); }", "global using System;", TestName = "a global using")]
  [TestCase("public static class C { public static int F(int n) => M.Max(n, 2); }", "global using M = System.Math;", TestName = "a global alias")]
  [TestCase("public static class C { public static int F(int n) => Max(n, 2); }", "global using static System.Math;", TestName = "a global static using")]
  public void AFile_FindsWhatAnotherDeclares(string first, string second) => Agrees(Files(first, second));

  /// <summary>The usings of the SDK: each namespace of the import subset, without a using in any file.</summary>
  [TestCase("ReadOnlySpan<int> s = new[] { n, 2 }; return s[0] + s.Length;")]
  [TestCase("var l = new List<int> { n, 2 }; return l.Count + l[0];")]
  [TestCase("return new[] { n, 2, 3 }.Select(x => x * 2).Sum();")]
  [TestCase("var s = new MemoryStream(); s.WriteByte(5); return (int)s.Length + n;")]
  [TestCase("var a = new[] { n, 5, 1 }; Array.Sort(a); return a[0];")]
  public void ImplicitUsings_AreThoseOfTheSdk(string body) => Agrees(Files($"public static class C {{ public static int F(int n) {{ {body} }} }}", "public static class D { public static string Id(string s) => s; }"), true);

  /// <summary>A using a file has as well is no error, and neither is a name of its own that hides one of the usings.</summary>
  [TestCase("using System; using System.Linq; public static class C { public static int F(int n) => Math.Abs(n); }")]
  [TestCase("namespace P; public static class C { public static int F(int n) => Timer.Of(n); } public static class Timer { public static int Of(int n) => n + 1; }")]
  public void ImplicitUsings_AreBesideThoseOfTheFile(string text) => Assert.That(Reasons(CSharpFrontend.Import(Files(text), _implicit)), Is.Empty);

  /// <summary>A type of <c>System.Net.Http</c> is known with the usings, so it is refused as a construct and not as an unknown name.</summary>
  [Test]
  public void AnHttpClient_IsRefusedByName() {
    const string text = "public static class C { public static bool F(HttpClient c) => c is null; }";
    Assert.That(CSharpFrontend.Import(Files(text), _implicit).Diagnostics.Select(diagnostic => diagnostic.Code), Is.Not.Empty.And.All.EqualTo("PLY1002"));
    Assert.That(CSharpFrontend.Import(Files(text)).Diagnostics.Select(diagnostic => diagnostic.Code), Is.Not.Empty.And.All.EqualTo("PLY1000"));
  }

  /// <summary>Test design 2: the name of the module follows the paths, not the order, whichever separator they have.</summary>
  [TestCase("a/B.cs", "a.cs")]
  [TestCase("a\\B.cs", "a.cs")]
  public void TheFiles_AreSortedByPath(string first, string second) {
    CSharpSource[] files = [new(first, "public static class First { public static int F(int n) => n; }"), new(second, "public static class Second { public static int G(int n) => n; }")];
    // '.' stands before '/' in ordinal order.
    Assert.That(CSharpFrontend.Import(files, new CSharpImportOptions()).Module!.Name, Is.EqualTo("Second"));
    Assert.That(CSharpFrontend.Import([.. files.Reverse()]).Module!.Name, Is.EqualTo("Second"));
  }

  /// <summary>Test design 2: one file is what it was, and files without a declaration say nothing.</summary>
  [TestCase("")]
  [TestCase("// nothing\n")]
  [TestCase("global using System;")]
  public void AnEmptyFile_IsIgnored(string empty) {
    var file = new CSharpSource("B.cs", "public static class C { public static int F(int n) => n; }");
    var alone = IrModuleFormat.Write(CSharpFrontend.Import(file.Path, file.Text).Module!);
    Assert.That(IrModuleFormat.Write(CSharpFrontend.Import([file], new CSharpImportOptions()).Module!), Is.EqualTo(alone));
    Assert.That(IrModuleFormat.Write(CSharpFrontend.Import([new("A.cs", empty), file, new("C.cs", empty)], new CSharpImportOptions()).Module!), Is.EqualTo(alone));
  }

  /// <summary>Test design 2: no file, and a path there twice.</summary>
  [Test]
  public void WhatIsNoSet_IsRefusedByName() {
    Assert.That(Reasons(CSharpFrontend.Import([], new CSharpImportOptions())), Is.EqualTo(new[] { "PLY1004 no C# file is given :0:0" }));
    var file = new CSharpSource("p/A.cs", "public static class C { public static int F(int n) => n; }");
    Assert.That(Reasons(CSharpFrontend.Import([file, new("B.cs", ""), file with { Path = "p\\A.cs" }, file], new CSharpImportOptions())),
      Is.EqualTo(new[] { "PLY1004 the C# file 'p/A.cs' is given 3 times p/A.cs:0:0" }));
  }

  /// <summary>Test design 4: an error is at its file, line and column, whatever the order.</summary>
  [Test]
  public void AnError_NamesItsFile() {
    var files = Files("public static class C { public static int F(int n) => n; }", "public static class D {\n  public static int G() => nothing;\n}");
    foreach (var order in new[] { files, [.. files.Reverse()] })
      Assert.That(Reasons(CSharpFrontend.Import(order, _implicit)), Is.EqualTo(new[] { "PLY1000 CS0103: The name 'nothing' does not exist in the current context B.cs:2:28" }));
  }

  /// <summary>The other options hold for a set as for a file.</summary>
  [Test]
  public void TheOptions_ReachTheImport() {
    var files = Files("public static class C { public static int F(int n) => n + 1; public static T Id<T>(T x) => x; }");
    var module = CSharpFrontend.Import(files, new CSharpImportOptions { CheckedByDefault = true, Instantiations = [new("Id", ["int"])] }).Module!;
    Assert.That(() => IrInterpreter.Call(module, "F", [int.MaxValue]), Throws.Exception);
    Assert.That(module.Functions, Has.Count.EqualTo(2));
    Assert.That(() => CSharpFrontend.Import(files, (CSharpImportOptions)null!), Throws.ArgumentNullException);
    Assert.That(() => CSharpFrontend.Import(null!, new CSharpImportOptions()), Throws.ArgumentNullException);
  }

  private const string Two = "private static readonly int s_a = 2; private static int Two() => s_a; private static int Up => s_a + 1;";

  /// <summary>
  /// Static initializers that need a field of another file: .NET gives two values for the two orders of the
  /// files, which the test holds, and the import refuses to choose.
  /// </summary>
  [TestCase(Two, "private static readonly int s_b = s_a + 1;", "", "s_a", TestName = "a field")]
  [TestCase("private static int A { get; } = 2;", "private static readonly int s_b = A + 1;", "", "A", TestName = "an automatic property")]
  [TestCase(Two, "private static int B { get; } = s_a + 1; private static int s_b => B;", "", "s_a", TestName = "the initializer of a property")]
  [TestCase(Two, "private static readonly int s_b = Two();", "", "s_a", TestName = "a method that reads it")]
  [TestCase(Two, "private static readonly int s_b = Up;", "", "s_a", TestName = "a property that computes from it")]
  [TestCase(Two, "private static readonly int s_b = D.Of(); internal static int Again() => Two();", "public static class D { public static int Of() => C.Again(); }", "s_a", TestName = "a method through another class")]
  [TestCase("internal static readonly int s_a = 2;", "private static readonly int s_b = D.V;", "public static class D { public static readonly int V = C.s_a; }", "s_a", TestName = "a field of a class whose initializer reads it")]
  [TestCase("internal static readonly int s_a = 2;", "private static readonly int s_b = D.V;", "public static class D { public static readonly int V; static D() { V = C.s_a; } }", "s_a", TestName = "a static constructor that reads it")]
  [TestCase("internal static readonly int s_a = 2;", "private static readonly int s_b = new D().V;", "public class D { public int V = C.s_a; }", "s_a", TestName = "an object whose initializer reads it")]
  [TestCase("internal static readonly int s_a = 2;", "private static readonly int s_b = new D().V;", "public class B { public int V; public B() { V = C.s_a; } } public class D : B { }", "s_a", TestName = "a base constructor that reads it")]
  [TestCase("internal static readonly int s_a = 2;", "private static readonly int s_b = ((B)new D()).V();", "public abstract class B { public abstract int V(); } public class D : B { public override int V() => C.s_a; }", "s_a", TestName = "an override that reads it")]
  [TestCase("internal static readonly int s_a = 2;", "private static readonly int s_b = ((I)new D()).V();", "public interface I { int V(); } public class D : I { public int V() => C.s_a; }", "s_a", TestName = "an interface member that reads it")]
  [TestCase("internal static readonly int s_a = 2;", "private static readonly int s_b = new D(3);", "public class D(int k) { public int K => k; public static implicit operator int(D d) => d.K + C.s_a; }", "s_a", TestName = "a conversion that reads it")]
  [TestCase("internal static readonly int s_a = 2;", "private static readonly int s_b = 3.Plus();", "public static class D { public static int Plus(this int k) => k + C.s_a; }", "s_a", TestName = "an extension method that reads it")]
  [TestCase(Two, "private static readonly int s_b = ((System.Func<int>)(() => s_a))();", "", "s_a", TestName = "a function value that is called")]
  public void AnInitializerThatNeedsAnotherFile_IsRefused(string first, string second, string beside, string needed) {
    var files = Files($"public static partial class C {{ {first} public static int F(int n) => s_b + n; }}", $"public static partial class C {{\n{second} }}", beside);
    var call = new PrototypeCall("F", [0]);
    Assert.That(PrototypeFixture.InvokedOutcome(Built(files, false, "C", "F"), call), Is.Not.EqualTo(PrototypeFixture.InvokedOutcome(Built(files.Reverse(), false, "C", "F"), call)), "the order matters in .NET");
    foreach (var order in new[] { files, [.. files.Reverse()] })
      Assert.That(Reasons(CSharpFrontend.Import(order)), Has.Some.StartsWith($"PLY1002 'an initializer that needs {needed} of another file, as the parts of C have no order' is not supported yet B.cs:2:"));
  }

  /// <summary>Initializers whose value no order changes are imported.</summary>
  [TestCase("private const int A = 2;", "private static readonly int s_b = A + 1; private static int B() => s_b;", TestName = "a constant of the other part")]
  [TestCase("private static readonly int s_a = 2;", "private static readonly int s_c = 3; private static readonly int s_b = s_c + nameof(s_a).Length; private static int B() => s_b;", TestName = "a field of its own part and a name")]
  [TestCase("private static readonly int s_a = 2;", "private static readonly int s_b = D.V; private static int B() => s_b;", TestName = "a field of another class")]
  [TestCase("private static readonly int s_a = 2; private static int Of(int k) => k + s_a;", "private static readonly System.Func<int, int>[] s_f = [Of, k => k * s_a]; private static int B() => s_f[0](1) + s_f[1](2);", TestName = "functions that are only kept")]
  [TestCase("private static readonly int s_a = 2;", "private static int B() => s_a + 1;", TestName = "a member that runs later")]
  public void AnInitializerNoOrderChanges_IsImported(string first, string second) {
    var files = Files($"public static partial class C {{ {first} public static int F(int n) => B() + n; }}", $"public static partial class C {{ {second} }}", "public static class D { public static readonly int V = 5; }");
    var call = new PrototypeCall("F", [0]);
    Assert.That(PrototypeFixture.InvokedOutcome(Built(files, false, "C", "F"), call), Is.EqualTo(PrototypeFixture.InvokedOutcome(Built(files.Reverse(), false, "C", "F"), call)), "the order does not matter in .NET");
    Agrees(files);
  }

  /// <summary>Within one file the textual order is that of the specification.</summary>
  [Test]
  public void PartsOfOneFile_KeepTheirOrder()
    => Agrees(Files("public static partial class C { private static readonly int s_a = 2; } public static partial class C { private static readonly int s_b = s_a + 1; public static int F(int n) => s_b + n; }"));

}
