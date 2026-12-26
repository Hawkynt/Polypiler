using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Classes the source declares in several <c>partial</c> parts (#3684): what the module computes, interpreted and
/// written back as C#, against the C# compiler's build of the same parts.
/// </summary>
[TestFixture]
public sealed class CSharpClassPartsTests {

  private const string Usings = "using System; ";

  private static IrModule AgreesWithDotNet(string types, string body) {
    var source = $"{Usings}{types} public static class Snippet {{ public static int F(int n) {{ {body} }} }}";
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Agrees(module, source);
    return module;
  }

  private static void Agrees(IrModule module, string source) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var original = GeneratedCSharp.Compile(source, false);
    var written = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content);
    foreach (var n in new[] { 0, 1, 5, -3 }) {
      var call = new PrototypeCall("F", [n]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(original.Outcome(call)), call.ToString());
      Assert.That(written.Outcome(call), Is.EqualTo(original.Outcome(call)), call.ToString());
    }
  }

  private static ImportResult Import(params string[] files)
    => CSharpFrontend.Import([.. files.Select((text, index) => new CSharpSource($"{(char)('A' + index)}.cs", text))]);

  private static IEnumerable<string> Reasons(ImportResult result) => result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message} {diagnostic.File}:{diagnostic.Line}");

  /// <summary>Test design 1: every kind of member in a part of its own.</summary>
  [TestCase("public partial class G { int _t = 1; public int At(int i) => _t + i; } public partial class G { public G(int a) { _t = a; } }", "return new G(n).At(1);", TestName = "a field and a constructor")]
  [TestCase("public partial class G { public G(int a) : this(a, 2) { } } public partial class G { int _s; public G(int a, int b) { _s = a * b; } public int S => _s; }", "return new G(n).S;", TestName = "constructors that chain across parts")]
  [TestCase("public partial class G { public int A { get; set; } = 3; } public partial class G { public int B { get; } = 4; public int C => A * B; }", "var g = new G(); g.A += n; return g.C;", TestName = "properties")]
  [TestCase("public partial class G { private int M(int k) => k + 1; } public partial class G { public int N(int k) => M(k) * 2; public int M(int k, int l) => k * l; }", "return new G().N(n) + new G().M(n, 3);", TestName = "methods and overloads")]
  [TestCase("public partial class G { private string _name; public int L => _name.Length; } public partial class G { public G(string name) { _name = name; } }", "return new G(\"abc\").L + n;", TestName = "a string the constructor of the other part gives")]
  [TestCase("public partial class G { private readonly int[] _a; public int L => _a.Length + _a[0]; } public partial class G { public G(int k) { _a = new int[] { k, 2 }; } }", "return new G(n).L;", TestName = "a read-only array the constructor of the other part gives")]
  [TestCase("public partial class G { private static int s_n = 2; public static void Up(int k) { s_n = k; } } public partial class G { private static readonly int[] T = { 4, 5 }; public static int Of(int i) => T[i] + s_n; }", "G.Up(n + 2); return G.Of(1) + n;", TestName = "static members")]
  [TestCase("public partial class G { private sealed class Node { public int V; } private enum K { X = 3 } } public partial class G { public int P(int k) { var node = new Node(); node.V = k; return node.V + (int)K.X; } }", "return new G().P(n);", TestName = "nested types")]
  [TestCase("public partial class G { public sealed partial class Node { public int V; } } public partial class G { public sealed partial class Node { public int W => V * 2; } }", "var node = new G.Node(); node.V = n; return node.W;", TestName = "a nested class of parts itself")]
  [TestCase("public partial class G { public int P => k * 2; public int Up() => ++k; } public partial class G(int k) { private readonly int _d = k + 1; public int D => _d; }", "var g = new G(n); g.Up(); return g.P * 100 + g.D;", TestName = "a primary constructor on the second part")]
  [TestCase("public partial record G { public int Sum => A + B; } public partial record G(int A, int B);", "return new G(n, 2).Sum + (new G(n, 2) == new G(n, 2) ? 100 : 0);", TestName = "a positional record")]
  [TestCase("public partial record G { public int A { get; init; } } public partial record G { public int B { get; init; } = 4; }", "var g = new G { A = n }; var h = new G { A = n, B = 4 }; return (g == h ? 1 : 0) + g.B;", TestName = "a record whose parts have fields")]
  [TestCase("public sealed partial class G<T> { private T[] _a = new T[4]; public void Put(int i, T v) => _a[i] = v; } public sealed partial class G<T> { public T At(int i) => _a[i]; }", "var g = new G<int>(); g.Put(2, n); var h = new G<long>(); h.Put(1, 3L); return g.At(2) + (int)h.At(1);", TestName = "a generic class")]
  [TestCase("public interface I { int P { get; } } public partial class G : I { public int P { get; private set; } = 2; } public partial class G { public int Twice() { P = P + 1; return P * 2; } }", "var g = new G(); I i = g; return g.Twice() * 10 + i.P + n;", TestName = "a property of an interface the other part writes")]
  public void Parts_AreOneClass(string types, string body) => AgreesWithDotNet(types, body);

  /// <summary>Test design 2: how many parts there are and what is in them.</summary>
  [TestCase("public partial class G { public int V = 2; }", "return new G().V + n;", TestName = "one part")]
  [TestCase("public partial class G { public int V = 2; } public partial class G { }", "return new G().V + n;", TestName = "a part without members")]
  [TestCase("public partial class G { } public partial class G { }", "return new G() is null ? 1 : n;", TestName = "parts without members")]
  [TestCase("public partial class G { int _a = 1; } public partial class G { int _b = 2; } public partial class G { int _c = 3; public int S(int k) => _a * 100 + _b * 10 + _c + k; }", "return new G().S(n);", TestName = "three parts")]
  [TestCase("internal static class C { private static int s; public static void Clear() { s = 0; } public static int Next(int k) { s = s * 10 + k; return s; } } public partial class G { public int A = C.Next(1); } public partial class G { public int B = C.Next(2); public int D = C.Next(3); }", "C.Clear(); var g = new G(); return g.A * 10000 + g.B * 1000 + g.D + n;", TestName = "initializers with an effect")]
  public void Parts_AreAnyNumber(string types, string body) => AgreesWithDotNet(types, body);

  /// <summary>Test design 3: what one part says holds for the class.</summary>
  [TestCase("public partial class G : I { } public partial class G { public int M(int k) => k + 1; }", "I i = new G(); return i.M(n);", TestName = "an interface on the first part")]
  [TestCase("public partial class G { public int M(int k) => k + 1; } public partial class G : I { }", "I i = new G(); return i.M(n);", TestName = "an interface on the second part")]
  [TestCase("public partial class G : I { public int M(int k) => k + 1; } public partial class G : I, J { public int N() => 2; }", "I i = new G(); J j = new G(); return i.M(n) + j.N();", TestName = "an interface on both parts")]
  [TestCase("public partial class G { public override int V(int k) => base.V(k) * 2; } public partial class G : A { }", "A a = new G(); return a.V(n);", TestName = "a base class on the second part")]
  [TestCase("public partial class G : A { public G() : base() { } } public partial class G : A { public override int V(int k) => k - 1; }", "A a = new G(); return a.V(n);", TestName = "a base class on both parts")]
  [TestCase("public partial class G { public abstract int W(int k); } public abstract partial class G { public int X(int k) => W(k) + 1; } public class H : G { public override int W(int k) => k * 3; }", "return new H().X(n);", TestName = "abstract on the second part")]
  [TestCase("partial class G { public int M(int k) => k + 1; } sealed partial class G { }", "return new G().M(n);", TestName = "sealed on the second part")]
  public void AModifierOrABase_IsOfTheClass(string types, string body)
    => AgreesWithDotNet("public interface I { int M(int k); } public interface J { int N(); } public class A { public virtual int V(int k) => k + 5; } " + types, body);

  /// <summary>Test design 3: a part that leaves <c>static</c> to another is a part of the static class.</summary>
  [Test]
  public void APartOfAStaticClass_NeedNotSaySo() {
    const string source = "public partial class Snippet { public static int F(int n) => G(n) + T.K(n); } public static partial class Snippet { static int G(int n) => n * 2; } partial class T { public static int K(int n) => n - 1; } static partial class T { }";
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Agrees(module, source);
    Assert.That((module.Name, module.Types.Count), Is.EqualTo(("Snippet", 0)));
  }

  /// <summary>Test design 2: the parts in files of their own, each read with its own usings; members and initializers in the order of the files.</summary>
  [Test]
  public void PartsInSeveralFiles_AreOneClass() {
    string[] files = [
      "public static class Snippet { public static int F(int n) { s = 0; var g = new G(n); return g.Low() * 100 + g.High() * 10 + s; } private static int s; public static int Next(int k) { s = s * 3 + k; return s; } }",
      "using E = System.Math; public partial class G { private readonly int _k = Snippet.Next(1); public int Low() => E.Min(_a, 3) + _k; }",
      "using E = System.MathF; public partial class G(int a) : I { private readonly int _a = Snippet.Next(2) + a; private readonly float _r = E.Sqrt(4f); public int High() => (int)_r + Up() + _t[1]; private int Up() { a++; return a; } private static readonly int[] _t = { 1, 2 }; }",
      "public interface I { int High(); }"
    ];
    var result = Import(files);
    Assert.That(Reasons(result), Is.Empty);
    Assert.That(result.Module!.Types.OfType<IrClassType>().Single().Fields.Select(field => field.Name), Is.EqualTo(new[] { "a", "_k", "_a", "_r" }));
    // One file cannot say E twice: the oracle has the names written out.
    Agrees(result.Module!, string.Concat(files).Replace("using E = System.Math; ", "").Replace("using E = System.MathF; ", "").Replace("E.Min", "System.Math.Min").Replace("E.Sqrt", "System.MathF.Sqrt"));
  }

  /// <summary>Test design 4: what a part cannot have is refused by name, where it stands.</summary>
  [TestCase("public partial class G { partial void M(); }", "a partial method")]
  [TestCase("public partial class G { public partial int M(); public partial int M() => 1; }", "a partial method")]
  [TestCase("public partial class G { public partial int P { get; } public partial int P => 1; }", "a partial property")]
  [TestCase("public partial class G { public event System.Action E; }", "an event")]
  [TestCase("public unsafe partial class G { }", "a unsafe class")]
  [TestCase("[System.Serializable] public partial class G { }", "the attribute System.Serializable")]
  [TestCase("public partial class G { public string S; }", "a string field that may be null, S")]
  [TestCase("public partial interface I { }", "a partial interface")]
  [TestCase("public partial struct V { }", "a partial struct")]
  [TestCase("public partial interface I { } public partial interface I { int M(); }", "a partial interface")]
  public void AMemberOfAPart_IsRefused(string part, string reason) {
    var result = Import("public static class Snippet { public static int F(int n) => n; } public partial class G { public int A; }", $"\n{part}");
    Assert.That(Reasons(result), Is.EqualTo(new[] { $"PLY1002 '{reason}' is not supported yet B.cs:2" }));
  }

  /// <summary>Test design 4: a struct of two parts is refused by name.</summary>
  [Test]
  public void AStructOfTwoParts_IsRefused()
    => Assert.That(Reasons(Import("public static class Snippet { public static int F(int n) => n; }", "public partial struct V { public int A; }", "public partial struct V { public int B; }")),
      Has.Some.EqualTo("PLY1002 'a partial struct' is not supported yet B.cs:1").And.All.StartsWith("PLY1002 "));

  /// <summary>Test design 4: a record of parts in a hierarchy is refused, wherever it says so.</summary>
  [TestCase("public partial record G { } public partial record G : R { } public record R;")]
  [TestCase("public partial record G { } public partial record R { } public partial record R : G { }")]
  public void ARecordInAHierarchy_IsRefused(string types)
    => Assert.That(Reasons(Import($"public static class Snippet {{ public static int F(int n) => n; }} {types}")), Is.Not.Empty.And.All.EqualTo("PLY1002 'a record in a hierarchy' is not supported yet A.cs:1"));

  /// <summary>Test design 4: a generic class of parts in a hierarchy is refused, wherever it says so.</summary>
  [TestCase("public partial class G<T> { } public partial class G<T> : A { } public class A { }")]
  [TestCase("public partial class G<T> { } public abstract partial class G<T> { }")]
  public void AGenericClassInAHierarchy_IsRefused(string types)
    => Assert.That(Reasons(Import($"public static class Snippet {{ public static int F(int n) => n; }} {types}")), Is.EqualTo(new[] { "PLY1002 'a generic class in a hierarchy' is not supported yet A.cs:1" }));

}
