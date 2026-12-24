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
/// Overloaded methods of the static class (#2902): what the imported module computes against the C#
/// compiler's build of the same source, the names in the IR and in C# output, and the refusals by name.
/// </summary>
[TestFixture]
public sealed class CSharpOverloadTests {

  private const string Header = "#nullable disable\nusing System;\n";

  private static string Snippet(string members, string types = "") => $"{types} public static class Snippet {{ {members} }}";

  /// <summary>The source imported, verified and run by the interpreter, against the C# compiler's build of it.</summary>
  private static IrModule AgreesWithDotNet(string source) {
    var module = PrototypeFixture.Import("Snippet.cs", Header + source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var call = new PrototypeCall("F", []);
    Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(GeneratedCSharp.Compile(Header + source, false).Outcome(call)));
    return module;
  }

  private static Dictionary<string, string?> Names(IrModule module) => module.Functions.Where(function => function.Name != "F").ToDictionary(function => function.Name, function => function.OverloadOf);

  /// <summary>Test design 1 and 2: every call, method group and initializer reaches the overload the compiler bound.</summary>
  [TestCase("static int G() => 1; static int G(int a) => a * 10; static int G(int a, int b) => a * b * 100; public static int F() => G() + G(2) + G(3, 4);", TestName = "number of parameters")]
  [TestCase("static int G(byte a) => 1; static int G(int a) => 20; static int G(long a) => 300; static int G(double a) => 4000; public static int F() => G((byte)5) + G(5) + G(5L) + G(5.0) + G('a') + G((short)5);", TestName = "kind of number")]
  [TestCase("static int G(int[] a) => a.Length; static int G(ReadOnlySpan<byte> a) => a.Length * 10; static int G(int a) => a * 100; static int G(string a) => a.Length * 1000; public static int F() => G(new int[2]) + G(new byte[3]) + G(4) + G(\"abcde\");", TestName = "sequence")]
  [TestCase("static int G(P a) => a.X; static int G(int a) => a * 10; public static int F() => G(new P { X = 3 }) + G(4);", TestName = "struct")]
  [TestCase("static int G(int a) => a; static int G(ref int a) { a += 5; return a * 10; } public static int F() { int x = 1; return G(x) + G(ref x) + Snippet.G(x); }", TestName = "by reference")]
  [TestCase("static int G(int a) => a; static int G(long a) => 100; public static int F() { Func<long, int> f = G; Func<int, int> g = Snippet.G; return f(1) + g(2); }", TestName = "method group")]
  [TestCase("static int s = G(4L); static int G(int a) => a; static int G(long a) => 100; public static int F() => s;", TestName = "initializer")]
  [TestCase("static int G(int a) => a; static int G(int a, int b = 5) => a * b * 10; static int G(int a, int b, int c, int d = 7) => a + b + c + d; public static int F() => G(1) + G(2, 3) + G(b: 4, a: 3) + G(1, 2, 3);", TestName = "default values")]
  [TestCase("static int G(int n) => n == 0 ? 0 : G(n - 1, 2) + 1; static int G(int n, int k) => n == 0 ? k : G(n - 1) + k; public static int F() => G(5);", TestName = "recursion")]
  public void Calls_ReachTheOverloadTheCompilerBound(string members) => AgreesWithDotNet(Snippet(members, "public struct P { public int X; }"));

  /// <summary>Test design 4: an overload is named after its parameters, one without any <c>_void</c>.</summary>
  [TestCase("int x", "G_i32"), TestCase("", "G_void"), TestCase("byte[] x, int y", "G_u8_array_i32"), TestCase("ReadOnlySpan<byte> x, Span<byte> y", "G_readonly_span_u8_span_u8")]
  [TestCase("ref int x, long y", "G_ref_i32_i64"), TestCase("char x", "G_u16_Char"), TestCase("P x", "G_P")]
  public void Overloads_AreNamedAfterTheirParameters(string parameters, string expected)
    => Assert.That(Names(AgreesWithDotNet(Snippet($"public static int G(string s) => 1; static int G({parameters}) => 2; public static int F() => G(\"\");", "public struct P { public int X; }"))).Keys,
      Is.EqualTo(new[] { "G", expected }));

  /// <summary>Test design 5: a name the source has, as a method, a field or a type, is not taken, nor one of another overload.</summary>
  [TestCase("static int G_i64(int a) => 3;", "", "G_i64_2"), TestCase("const int G_i64 = 3;", "", "G_i64_2"), TestCase("", "public struct G_i64 { public int X; }", "G_i64_2")]
  [TestCase("static int G_i64(int a) => 3; static int G_i64_2() => 3;", "", "G_i64_3")]
  public void ATakenName_GetsANumber(string members, string types, string expected)
    => Assert.That(Names(AgreesWithDotNet(Snippet($"static int G(int a) => 1; static int G(long a) => 2; {members} public static int F() => G(1L);", types))).Keys, Does.Contain(expected));

  [Test]
  public void TwoOverloadsOfOneSpelling_GetANumber() {
    var names = Names(AgreesWithDotNet(Snippet("static int G() => 1; static int G(A_B a, int c) => 2; static int G(A a, B_i32 c) => 3; public static int F() => G(new A(), new B_i32());",
      "public struct A { public int X; } public struct A_B { public int X; } public struct B_i32 { public int X; }")));
    Assert.That(names.Keys, Is.EqualTo(new[] { "G", "G_A_B_i32", "G_A_B_i32_2" }));
  }

  /// <summary>Test design 6: the first public overload keeps the name, or the first where none is public.</summary>
  [TestCase("static", "public static", "G_i32,G"), TestCase("static", "static", "G,G_i64"), TestCase("public static", "public static", "G,G_i64"), TestCase("public static", "static", "G,G_i64")]
  public void ThePublicOverload_KeepsTheName(string first, string second, string expected)
    => Assert.That(Names(AgreesWithDotNet(Snippet($"{first} int G(int a) => 1; {second} int G(long a) => 2; public static int F() => G(1) * 10 + G(1L);"))).Keys, Is.EqualTo(expected.Split(',')));

  /// <summary>Test design 7: an overload has the name of the source in C# where C# binds its calls whatever the arguments look like.</summary>
  [TestCase("public", "int a", "int a, int b", true), TestCase("public", "ReadOnlySpan<byte> a, int b", "ReadOnlySpan<byte> a, Span<byte> b", true)]
  [TestCase("public", "string a", "int a", true), TestCase("public", "int a", "byte[] a", true), TestCase("public", "int a", "byte a", false)]
  [TestCase("public", "byte[] a", "ReadOnlySpan<byte> a", false), TestCase("public", "P a", "int a", false), TestCase("private", "int a", "int a, int b", false)]
  [TestCase("public", "int a", "int a, int b = 5", false), TestCase("public", "int a", "int a, int b, int c = 5", true)]
  [TestCase("public", "int a = 1", "int a, int b", true), TestCase("public", "int a", "byte[] a, int b = 5", true)]
  public void OverloadsCSharpTellsApart_AreSpelledAlike(string access, string first, string second, bool alike) {
    var module = PrototypeFixture.Import("Snippet.cs", Header + Snippet($"public static int G({first}) => 1; {access} static int G({second}) => 2;", "public struct P { public int X; }"));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(module.Functions.Select(function => function.OverloadOf), Is.EqualTo(new[] { null, alike ? "G" : null }));
  }

  /// <summary>Test design 3: the shape of LzjbDecompressor and its like, written back for each profile, compiles and computes what the source computes.</summary>
  [TestCase("net10.0"), TestCase("net4.8"), TestCase("net2.0"), TestCase("narrow8")]
  public void WrittenBack_TheOverloadsCompileAndCompute(string profile) {
    var source = Snippet("""
      public static byte[] Decode(ReadOnlySpan<byte> data, int length) { var output = new byte[length]; Decode(data, output); return output; }
      public static int Decode(ReadOnlySpan<byte> data, Span<byte> output) { for (var i = 0; i < output.Length; ++i) output[i] = (byte)(data[i] ^ 0x5A); return output.Length; }
      public static int Decode(ReadOnlySpan<byte> data) => data.Length;
      public static int Decode(byte data) => 1000;
      public static int Decode(int data) => 2000;
      public static int F() { var data = new byte[] { 1, 2, 3 }; return Decode(data, 3)[2] + Decode(data, new byte[2]) * 100 + Decode(data) * 10 + Decode((byte)5) + Decode(5); }
      """);
    var module = AgreesWithDotNet(source);
    var target = CSharpProfile.Parse(profile);
    var text = LegalizedCSharp.Emit(module, target)[0].Content;
    // The test profile narrow8 is .NET 10 with 8-bit limbs and has no reference assemblies of its own.
    if (profile != "narrow8")
      Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);

    if (profile is "net10.0" or "narrow8") {
      var call = new PrototypeCall("F", []);
      Assert.That(GeneratedCSharp.Compile(text, false).Outcome(call), Is.EqualTo(GeneratedCSharp.Compile(Header + source, false).Outcome(call)), text);
      Assert.That(text, Does.Contain(" Decode(global::System.ReadOnlySpan<byte> data, global::System.Span<byte> output)").And.Contain("Decode_i32(int data)"));
    }
  }

  /// <summary>Test design 8: overloads of a method that is no function of the module, and a type outside the subset, are refused by name.</summary>
  [TestCase("static int G(int a) => a; static int G<T>(T a, int b) => b; public static int F() => 1;", "overloading of the generic, native or intrinsic method G")]
  [TestCase("static int G(int a) => a; [System.Runtime.InteropServices.DllImport(\"c\")] static extern int G(long a); public static int F() => 1;", "overloading of the generic, native or intrinsic method G")]
  [TestCase("static int G(int a) => a; static int G(object a) => 1; public static int F() => 1;", "object")]
  public void Refusals_AreNamed(string members, string what) {
    var result = CSharpFrontend.Import("Snippet.cs", Header + Snippet(members));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Message)), Has.Some.EqualTo((CSharpFrontend.Unsupported, $"'{what}' is not supported yet")));
  }

  [Test]
  public void AnOverloadOfAnIntrinsic_IsRefused() {
    var result = CSharpFrontend.ImportLibrary([new CSharpSource("L.cs", "public static class L { public static double S(double a) => a; public static float S(float a) => a; }")],
      new Dictionary<string, IrIntrinsicOp> { ["S"] = IrIntrinsicOp.Sin });
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.EqualTo("'overloading of the generic, native or intrinsic method S' is not supported yet"));
  }

}
