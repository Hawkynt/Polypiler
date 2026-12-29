using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>The types of the fields of a struct (#3669): one no struct of the IR can hold is refused by name, at the field.</summary>
[TestFixture]
public sealed class CSharpStructFieldTests {

  private static ImportResult Import(string type) => CSharpFrontend.Import("Snippet.cs",
    $"using System; using System.Collections.Generic; public enum K {{ A }} public struct V {{ public int X; }} {type} public static class Snippet {{ public static int F(int n) => n; }}");

  /// <summary>Test design 1: each kind of type, in each form of a field.</summary>
  [TestCase("string", "string")]
  [TestCase("ReadOnlyMemory<byte>", "System.ReadOnlyMemory<byte>")]
  [TestCase("Memory<int>", "System.Memory<int>")]
  [TestCase("(int, int)?", "(int, int)?")]
  [TestCase("V?", "V?")]
  [TestCase("string[]", "string[]")]
  [TestCase("bool[]", "bool[]")]
  public void Field_IsRefusedByName(string type, string shown) {
    foreach (var form in new[] {
      $"public struct T {{ public {type} N; }}", $"public readonly struct T {{ public {type} N {{ get; }} }}", $"public readonly record struct T({type} N, int Q);"
    }) {
      var diagnostic = Import(form).Diagnostics.Single();
      Assert.That($"{diagnostic.Code} {diagnostic.Message}", Is.EqualTo($"PLY1002 'a field of the type {shown} of a struct' is not supported yet"), form);
    }
  }

  /// <summary>Test design 2: the types beside them that a struct holds.</summary>
  [TestCase("int")]
  [TestCase("K")]
  [TestCase("bool")]
  [TestCase("double")]
  [TestCase("char")]
  [TestCase("V")]
  [TestCase("(int, int)")]
  [TestCase("byte[]")]
  [TestCase("int?")]
  [TestCase("bool?")]
  public void Field_IsHeld(string type) {
    var result = Import($"public readonly record struct T({type} N, int Q);");
    Assert.That(result.Diagnostics, Is.Empty);
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
  }

}
