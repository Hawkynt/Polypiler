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
/// Several static classes in one module (#2971): what the imported module computes against the C#
/// compiler's build of the same source, which class is the host, the names of the others' members, what
/// code outside the module sees, and the refusals by name.
/// </summary>
[TestFixture]
public sealed class CSharpStaticClassesTests {

  private const string Header = "#nullable disable\nusing System;\n";

  /// <summary>The source imported, verified and run by the interpreter, against the C# compiler's build of it.</summary>
  private static IrModule AgreesWithDotNet(string source) {
    var module = PrototypeFixture.Import("Snippet.cs", Header + source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var call = new PrototypeCall("F", []);
    Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(GeneratedCSharp.Compile(Header + source, false).Outcome(call)));
    return module;
  }

  private static ImportResult Import(params (string Path, string Text)[] files)
    => CSharpFrontend.Import(files.Select(file => new CSharpSource(file.Path, file.Text)).ToList());

  private static IEnumerable<string> Messages(ImportResult result) => result.Diagnostics.Select(diagnostic => diagnostic.Message);

  /// <summary>Test design 1 and 2: every member of the other class is reached, whichever stands first and however it is named.</summary>
  [TestCase("static int G(int a) => a * 2;", "T.G(3)", TestName = "a method")]
  [TestCase("internal const int K = 7; internal static readonly int[] Table = [1, 2, 3];", "T.K + T.Table[2]", TestName = "a constant and a table")]
  [TestCase("internal static readonly int[] Table = Build(); static int[] Build() { var t = new int[4]; for (var i = 0; i < 4; ++i) t[i] = i * i; return t; }", "T.Table[3]", TestName = "a computed table")]
  [TestCase("static int s; internal static int Next() => ++s;", "T.Next() * 10 + T.Next()", TestName = "state")]
  [TestCase("internal static int G(int a) => a; internal static int G(int a, int b) => a * b; internal static int G(long a) => 100;", "T.G(1) + T.G(2, 3) + T.G(4L)", TestName = "overloads")]
  [TestCase("internal static int G(int a, int b = 5) => a * b;", "T.G(1) + T.G(b: 2, a: 3)", TestName = "default values and named arguments")]
  [TestCase("internal static T1 Id<T1>(T1 a) => a; internal static int G(int a) => Id(a) + (int)Id(2L);", "T.G(1) + T.Id(5)", TestName = "a generic method")]
  [TestCase("internal static void Set(ref int a, out int b) { a += 1; b = a * 2; }", "Two()", TestName = "parameters by reference")]
  [TestCase("internal static int G(int a) => a * 3;", "Apply(T.G)", TestName = "a method group")]
  [TestCase("internal enum E { A = 3 } internal struct P { public int X; } internal static P Make(E e) => new P { X = (int)e };", "T.Make(T.E.A).X", TestName = "types nested in it")]
  [TestCase("internal static class U { internal static int G() => 9; } internal static int G() => U.G() + 1;", "T.G() * T.U.G()", TestName = "a static class nested in it")]
  [TestCase("internal static int G(int n) => n == 0 ? 0 : Snippet.Back(n - 1) + 1;", "T.G(4)", TestName = "recursion through both")]
  public void Members_AreReached(string members, string value) {
    var other = $"internal static class T {{ {members.Replace("static int G(int a) => a * 2;", "internal static int G(int a) => a * 2;")} }}";
    var helpers = value switch {
      "Two()" => "static int Two() { var a = 1; T.Set(ref a, out var b); return a * 10 + b; }",
      "Apply(T.G)" => "static int Apply(Func<int, int> f) => f(5);",
      "T.G(4)" => "internal static int Back(int n) => T.G(n);",
      _ => ""
    };
    var host = $"public static class Snippet {{ public static int F() => {value}; {helpers} }}";
    Assert.That(AgreesWithDotNet($"{other} {host}").Name, Is.EqualTo("Snippet"));
    Assert.That(AgreesWithDotNet($"{host} {other}").Name, Is.EqualTo("Snippet"));
  }

  [Test]
  public void UsingStatic_ReachesTheOtherClass()
    => AgreesWithDotNet("using static N.T; namespace N; internal static class T { internal const int K = 2; internal static int G() => 4; internal static readonly byte[] B = [6]; } public static class Snippet { public static int F() => G() * K + B[0]; }");

  [Test]
  public void AStaticClassNestedInTheHost_IsLoweredBesideIt() {
    var module = AgreesWithDotNet("public static class Snippet { static class Inner { internal static readonly int[] T = [4, 5]; internal static int G(int a) => T[a]; } public static int F() => Inner.G(1); }");
    Assert.That(module.Functions.Select(function => (function.Name, function.IsPublic)), Is.EquivalentTo(new[] { ("F", true), ("Inner_G", false) }));
    Assert.That(module.Constants.Select(constant => constant.Name), Is.EqualTo(new[] { "Inner_T" }));
  }

  /// <summary>Test design 3: the host is the first public class, or the first where none is public.</summary>
  [TestCase("internal", "public", "B"), TestCase("public", "public", "A"), TestCase("internal", "internal", "A"), TestCase("public", "internal", "A")]
  public void TheHost_IsTheFirstPublicClass(string first, string second, string expected) {
    var module = Import(("A.cs", $"{first} static class A {{ public static int F() => 1; }}"), ("B.cs", $"{second} static class B {{ public static int F() => 2; }}")).Module!;
    Assert.That(module.Name, Is.EqualTo(expected));
    Assert.That(IrInterpreter.Call(module, "F", []), Is.EqualTo(expected == "A" ? 1 : 2));
    Assert.That(module.Functions.Select(function => function.Name), Is.EquivalentTo(new[] { "F", expected == "A" ? "B_F" : "A_F" }));
  }

  /// <summary>Test design 4: a member is public where its class is.</summary>
  [TestCase("public", "public", true), TestCase("public", "internal", false), TestCase("internal", "public", false), TestCase("internal", "private", false)]
  public void AMember_IsPublicWhereItsClassIs(string type, string member, bool expected) {
    var module = Import(("A.cs", $"public static class A {{ public static int F() => 1; }} {type} static class B {{ {member} static int G(int a) => a; {member} static int G(int a, int b) => b; }}")).Module!;
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(module.Functions.Where(function => function.Name != "F").Select(function => (function.Name, function.IsPublic, function.OverloadOf)),
      Is.EqualTo(new[] { ("B_G", expected, null), ("B_G_i32_i32", expected, expected ? "B_G" : null) }));
  }

  /// <summary>Test design 5: a name the source has, or one made for another class, is not taken.</summary>
  [TestCase("static int T_G() => 1;", "", "T_G_2"), TestCase("", "public struct T_G { public int X; }", "T_G_2")]
  [TestCase("static class T { internal static int G() => 7; }", "", "T_G_2")]
  public void ATakenName_GetsANumber(string members, string types, string expected)
    => Assert.That(AgreesWithDotNet($"{types} internal static class T {{ internal static int G() => 5; }} public static class Snippet {{ {members} public static int F() => global::T.G(); }}")
      .Functions.Select(function => function.Name), Does.Contain(expected));

  /// <summary>Test design 6: parts of the classes in several files, one of which declares types alone.</summary>
  [Test]
  public void SeveralFiles_BecomeOneModule() {
    var result = Import(
      ("Token.cs", "namespace N;\ninternal readonly struct Token { public readonly int Length; public Token(int length) { this.Length = length; } }\ninternal enum Kind { None, Some = 4 }"),
      ("T1.cs", "namespace N;\ninternal static partial class T { internal static readonly int[] A = [1, 2]; }"),
      ("Host.cs", "namespace N;\npublic static class Host { public static int F() => T.B[1] + T.Of(new Token(3)) + (int)Kind.Some; }"),
      ("T2.cs", "namespace N;\ninternal static partial class T { internal static readonly int[] B = [10, 20]; internal static int Of(Token t) => t.Length * A[1]; }"));
    Assert.That(result.Diagnostics, Is.Empty);
    Assert.That((result.Module!.Name, IrInterpreter.Call(result.Module, "F", [])), Is.EqualTo(("Host", 30)));
  }

  /// <summary>Test design 7: C# written back compiles and computes the same.</summary>
  [TestCase("net10.0"), TestCase("net2.0")]
  public void WrittenBack_ItCompilesAndComputes(string profile) {
    var source = "internal static class T { internal static readonly uint[] Crc = Build(); static uint[] Build() { var t = new uint[4]; for (var i = 0; i < 4; ++i) t[i] = (uint)i * 77; return t; } internal static int G(int a) => a + 1; internal static int G(int a, int b) => a * b; } "
      + "public static class Snippet { public static int F() => (int)T.Crc[3] + T.G(1) + T.G(2, 3); }";
    var module = AgreesWithDotNet(source);
    var target = CSharpProfile.Parse(profile);
    var text = LegalizedCSharp.Emit(module, target)[0].Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);
    if (profile == "net10.0")
      Assert.That(GeneratedCSharp.Compile(text, false).Outcome(new PrototypeCall("F", [])), Is.EqualTo(GeneratedCSharp.Compile(Header + source, false).Outcome(new PrototypeCall("F", []))), text);
  }

  /// <summary>Test design 8: what one of the classes has that the subset has not is refused by name.</summary>
  [TestCase("internal static class T<X> { }", "a generic class")]
  [TestCase("namespace N { }", "a file that is not one namespace of types")]
  [TestCase("internal static class T { static T() { } }", "a static constructor")]
  [TestCase("internal static class T { internal static int P => new int[1].Length; }", "a static property that is not a constant")]
  [TestCase("internal static class T { internal static int G(this int a) => a; }", "this")]
  [TestCase("internal static class T { [System.Runtime.InteropServices.DllImport(\"c\")] internal static extern int abs(int a); }", "the native function abs of a static class beside the host")]
  [TestCase("public static class T { public static int S; }", "a public mutable static field S")]
  [TestCase("internal static class T { internal static readonly int A = U.G() + U.B[0]; } internal static class U { internal static readonly int[] B = new int[2]; internal static int G() => 1; }", "an initializer that reads the field B, which is not initialised before it")]
  public void Refusals_AreNamed(string other, string what) {
    var result = Import(("Snippet.cs", $"public static class Snippet {{ public static int F() => 1; }} {other}"));
    Assert.That(result.Module, Is.Null);
    Assert.That(Messages(result), Is.EqualTo(new[] { $"'{what}' is not supported yet" }));
  }

  [Test]
  public void AMutableFieldAnInternalClassShows_IsState()
    => AgreesWithDotNet("internal static class T { public static int S = 4; } public static class Snippet { public static int F() { T.S += 2; return T.S; } }");

  [Test]
  public void APublicGenericMethodOfAnotherClass_IsInstantiatedByItsQualifiedName() {
    const string source = "public static class A { public static int F() => 1; } public static class T { public static X Id<X>(X a) => a; }";
    Assert.That(Messages(Import(("A.cs", source))), Is.EqualTo(new[] { "'T_Id' has no instantiation; name one with --instantiate" }));
    var result = CSharpFrontend.Import([new CSharpSource("A.cs", source)], false, [new CSharpInstantiation("T_Id", ["int"])]);
    Assert.That(result.Module!.Functions.Select(function => function.Name), Does.Contain("T_Id<i32>"));
  }

}
