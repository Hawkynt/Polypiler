using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Initializers of static fields that no initializer of the IR can hold, a list passed as a span among them
/// (#3110): what the imported module computes against the C# compiler's build of the same source, the
/// function the module has for one, and what is refused by name.
/// </summary>
[TestFixture]
public sealed class CSharpInitializerTests {

  private const string Copy = "private static byte[] Copy(ReadOnlySpan<byte> x) { var r = new byte[x.Length]; for (var i = 0; i < r.Length; ++i) r[i] = (byte)(x[i] + 1); return r; } ";

  private static string Source(string members, string types = "") => $"#nullable disable\nusing System; using System.Buffers.Binary; using System.Collections.Generic;\n{types} public static class Snippet {{ {members} }}";

  /// <summary>Holds the result of <c>F</c>, also where it traps, against the C# compiler's build.</summary>
  private static IrModule AgreesWithDotNet(string members, string types = "") {
    var source = Source(members, types);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var argument in new[] { 0, 1, 2 }) {
      var call = new PrototypeCall("F", [argument]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static string[] Made(IrModule module) => [.. module.Functions.Select(function => function.Name).Where(name => name.Contains("_initial"))];

  /// <summary>Test design 1: an array, a list of elements, a part of either and a table as a span argument.</summary>
  [TestCase("static readonly byte[] G = Copy([1, 2, 3]);", TestName = "a list")]
  [TestCase("static readonly byte[] G = Copy(new byte[] { 1, 2, 3 });", TestName = "a new array")]
  [TestCase("static readonly byte[] G = Copy(new byte[] { 1, 2, 3, 4 }.AsSpan(1));", TestName = "a part of an array")]
  [TestCase("static readonly byte[] T = [4, 5, 6]; static readonly byte[] G = Copy(T);", TestName = "a table")]
  [TestCase("static readonly byte[] G = Copy(Copy([1, 2, 3]));", TestName = "a call in a call")]
  [TestCase("static byte[] G = { Copy([7])[0], 2, Copy([9, 8])[1] };", TestName = "elements of a list")]
  public void SpanArgument_IsComputedOnce(string field)
    => Assert.That(Made(AgreesWithDotNet($"{Copy} private {field} public static int F(int n) {{ return ++G[n]; }}")), Is.EqualTo(new[] { "G_initial" }));

  /// <summary>Test design 2: the types a static field may have, and other expressions no initializer of the IR holds.</summary>
  [TestCase("static readonly int G = Copy([1, 2])[1]; public static int F(int n) => G + n;")]
  [TestCase("static readonly bool G = Copy([1]).Length == 1; public static int F(int n) => G ? n : -1;")]
  [TestCase("static readonly double G = Copy([1])[0] / 4.0; public static double F(int n) => G * n;")]
  [TestCase("static readonly string G = \"a\" + Copy([1, 2]).Length; public static string F(int n) => G + n;")]
  [TestCase("static readonly List<byte> G = new List<byte>(Copy([1, 2])); public static int F(int n) => G.Count + n;")]
  [TestCase("static readonly byte[][] G = { Copy([1, 2, 3]), Copy([4, 5, 6]) }; public static int F(int n) => G[1][n];")]
  [TestCase("static readonly uint G = BinaryPrimitives.ReadUInt32LittleEndian([1, 2, 3, 4]); public static uint F(int n) => G >> n;")]
  [TestCase("static readonly int[] T = [1, 2]; static readonly int[] G = [.. T, 3]; public static int F(int n) => ++G[n];")]
  [TestCase("static readonly int[] T = [1, 2, 3]; static readonly int[] G = [.. T]; public static int F(int n) => ++G[n] + T[n];")]
  public void OtherType_IsComputedOnce(string members) => Assert.That(Made(AgreesWithDotNet(Copy + members)), Is.EqualTo(new[] { "G_initial" }));

  /// <summary>Test design 3: fields of a class and of another static class, and a name of the source that the function would have.</summary>
  [Test]
  public void Place_NamesTheFunction() {
    var module = AgreesWithDotNet($"{Copy} static readonly byte[] G = Copy([1, 2, 3]); static int G_initial(int x) => x * 2; public static int F(int n) => G_initial(G[n]) + Tables.T[n] + new Box().Get(n);",
      "static class Tables { static byte[] Same(ReadOnlySpan<byte> x) => x.ToArray(); internal static readonly byte[] T = Same([7, 8, 9]); } sealed class Box { static readonly byte[] B = Of([3, 2, 1]); static byte[] Of(ReadOnlySpan<byte> x) => x.ToArray(); public int Get(int n) => B[n]; }");
    Assert.That(Made(module), Is.EquivalentTo(new[] { "G_initial", "G_initial_2", "Tables_T_initial", "Box_B_initial" }));
  }

  /// <summary>Test design 3: a field of a class whose initializer names members the class shows to itself alone, which the module's function reaches.</summary>
  [TestCase("static readonly byte[] G = Of([3, 2, 1]); static byte[] Of(ReadOnlySpan<byte> x) => x.ToArray(); public static int Get(int n) => G[n];", TestName = "a private method")]
  [TestCase("static readonly int[] G = Of(3); static int[] Of(int n) => new int[n]; public static int Get(int n) => G[n] + G.Length;", TestName = "a private method without a span")]
  [TestCase("static readonly Box G = new Box(4); int _v; Box(int v) { _v = v; } public static int Get(int n) => G._v + n;", TestName = "a private constructor")]
  [TestCase("static readonly int G = new Box(4).V; int _v; Box(int v) { _v = v; } int V => _v * 2; public static int Get(int n) => G + n;", TestName = "a private property")]
  [TestCase("static readonly int G = new Box().V(2); public virtual int V(int x) => x * 2; public static int Get(int n) => G + n;", TestName = "a virtual method")]
  public void MemberOfTheClass_IsReached(string members) {
    var types = $"class Box {{ {members} }}";
    var module = AgreesWithDotNet("public static int F(int n) => Box.Get(n);", types);
    Assert.That(Made(module), Is.EqualTo(new[] { "Box_G_initial" }));
    foreach (var profile in new[] { "net10.0", "net2.0" }) {
      var target = CSharpProfile.Parse(profile);
      var text = LegalizedCSharp.Emit(module, target)[0].Content;
      Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);
    }
  }

  /// <summary>Test design 4: an empty list, and lists of one element.</summary>
  [TestCase("[]", 0), TestCase("[5]", 1)]
  public void Boundary_IsTheLengthOfTheList(string list, int length)
    => Assert.That(IrInterpreter.Call(PrototypeFixture.Import("Snippet.cs", Source($"{Copy} static readonly byte[] G = Copy({list}); public static int F() => G.Length;")), "F", []), Is.EqualTo(length));

  /// <summary>Test design 5: what an initializer of the IR holds stays one, without a function.</summary>
  [TestCase("static readonly int[] G = Twice(4); static int[] Twice(int n) => new int[n * 2]; public static int F(int n) => G.Length + n;")]
  [TestCase("static readonly List<int> G = new List<int>(); public static int F(int n) => G.Count + n;")]
  [TestCase("static int G = 3; static int H = G * 2; public static int F(int n) => H + n;")]
  public void PlainInitializer_HasNoFunction(string members) => Assert.That(Made(AgreesWithDotNet(members)), Is.Empty);

  /// <summary>Test design 6: an initializer in a function that reads or writes a static field, itself or through a call.</summary>
  [TestCase("static byte[] A = Copy([1]); static readonly byte[] G = Copy(A); public static int F(int n) => ++A[0] + G[n];")]
  [TestCase("static int _n; static byte[] Count(ReadOnlySpan<byte> x) { ++_n; return x.ToArray(); } static readonly byte[] G = Count([1]); public static int F(int n) => G[n] + _n;")]
  [TestCase("static readonly int[] A = { 1 }; static readonly int[] G = [.. A, 2]; public static int F(int n) => ++A[0] + G[n];")]
  public void StaticFieldInTheFunction_IsRefusedByName(string members) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(Copy + members));
    Assert.That(result.Module, Is.Null);
    Assert.That((result.Diagnostics.Single().Code, result.Diagnostics.Single().Message),
      Is.EqualTo(("PLY1002", "'an initializer of G that needs a function of its own and reads or writes a static field' is not supported yet")));
  }

}
