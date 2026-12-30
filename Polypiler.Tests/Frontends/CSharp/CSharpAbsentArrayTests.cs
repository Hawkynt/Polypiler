using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Read-only array fields a constructor may leave <c>null</c> (#3680): what the module computes, interpreted and written
/// back as C#, against the C# compiler's build of the same source, and which fields stay read-only.
/// </summary>
[TestFixture]
public sealed class CSharpAbsentArrayTests {

  private const string Read = "public int G() => T == null ? -1 : T.Length + T[0];";

  private static IrField AgreesWithDotNet(string members, string body) {
    var source = $"public class A {{ {members} {Read} }} public static class Snippet {{ public static int F(int n) {{ {body} }} }}";
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var original = GeneratedCSharp.Compile(source, false);
    var written = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content);
    foreach (var n in new[] { 0, 1, 5, -3 }) {
      var call = new PrototypeCall("F", [n]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(original.Outcome(call)), call.ToString());
      Assert.That(written.Outcome(call), Is.EqualTo(original.Outcome(call)), call.ToString());
    }

    return module.Types.OfType<IrClassType>().Single().Fields.First(field => field.Name == "T");
  }

  /// <summary>Test design 1: the ways a constructor leaves the field without an array.</summary>
  [TestCase("public readonly byte[] T; public A(bool b) { if (b) this.T = new byte[3]; }", "return new A(n > 0).G();", TestName = "in a branch")]
  [TestCase("public readonly byte[] T; public A(int n) { }", "return new A(n).G();", TestName = "never")]
  [TestCase("public readonly byte[] T;", "return new A().G() + n;", TestName = "no constructor")]
  [TestCase("public byte[] T { get; } public A(bool b) { if (b) T = new byte[3]; }", "return new A(n > 0).G();", TestName = "an automatic property")]
  [TestCase("public readonly byte[] T; public A(int n) { T = new byte[2]; } public A(bool b) { }", "return n > 0 ? new A(n).G() : new A(true).G();", TestName = "one constructor of two")]
  public void Field_MayBeAbsent(string members, string body) => Assert.That(AgreesWithDotNet(members, body).IsReadOnly, Is.False);

  /// <summary>Test design 2: fields every constructor gives an array, which stay read-only.</summary>
  [TestCase("public readonly byte[] T = new byte[2];", "return new A().G() + n;", TestName = "an initializer")]
  [TestCase("public readonly byte[] T; public A(int n) { T = new byte[2]; }", "return new A(n).G();", TestName = "the constructor")]
  [TestCase("public readonly byte[] T; public A(int n) => this.T = new byte[2];", "return new A(n).G();", TestName = "a constructor of one expression")]
  [TestCase("public readonly byte[] T; public A(int n) { T = new byte[2]; } public A() : this(3) { }", "return new A().G() + n;", TestName = "a chained constructor")]
  [TestCase("public readonly byte[] T; public readonly byte[] U; public A(int n) { U = T = new byte[2]; }", "var a = new A(n); return a.G() + a.U.Length;", TestName = "a chain of assignments")]
  [TestCase("public readonly byte[] T; public A(int n) { int x; (x, T) = (n, new byte[2]); }", "return new A(n).G();", TestName = "a tuple")]
  public void Field_StaysReadOnly(string members, string body) => Assert.That(AgreesWithDotNet(members, body).IsReadOnly, Is.True);

  /// <summary>Test design 2: a generic class.</summary>
  [TestCase("public class G<T> { readonly T[] _t; public G(T a) { _t = new T[] { a, a }; } public T At(int i) => _t[i]; }", "return new G<int>(n).At(1);")]
  public void Field_OfAnotherKindOfClass_StaysReadOnly(string type, string body) {
    var module = PrototypeFixture.Import("Snippet.cs", $"{type} public static class Snippet {{ public static int F(int n) {{ {body} }} }}");
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(module.Types.OfType<IrClassType>().Single().Fields.Single().IsReadOnly, Is.True);
  }

}
