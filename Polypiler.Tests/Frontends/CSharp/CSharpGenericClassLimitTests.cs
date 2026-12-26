using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// A generic class whose instantiations do not end is refused by name (#3531); up to the limit they are
/// held against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpGenericClassLimitTests {

  private static void AgreesWithDotNet(string source, int classes) {
    var module = PrototypeFixture.Import("Snippet.cs", source);
    var built = GeneratedCSharp.CompileSource(source);
    Assert.Multiple(() => {
      Assert.That(IrVerifier.Verify(module), Is.Empty);
      Assert.That(module.Types.OfType<IrClassType>().Count(type => type.Origin is not null), Is.EqualTo(classes));
      foreach (var n in new[] { 0, 1, 3 }) {
        var call = new PrototypeCall("F", [n]);
        Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
      }
    });
  }

  private static void IsRefused(string source, string construct) {
    var import = CSharpFrontend.Import("Snippet.cs", source);
    Assert.Multiple(() => {
      Assert.That(import.Module, Is.Null);
      Assert.That(import.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Is.EqualTo(new[] { $"PLY1002 '{construct}' is not supported yet" }));
    });
  }

  /// <summary>A class used with arrays of <c>int</c>, one dimension deeper each time, the first of them as deep as asked.</summary>
  private static string Uses(int count, int first = 0) {
    var calls = string.Join(" + ", Enumerable.Range(first, count).Select(depth => $"new Tag<int{string.Concat(Enumerable.Repeat("[]", depth))}>().Of(n)"));
    return $"public sealed class Tag<T> {{ public int Of(int n) => n + 1; }} public static class Snippet {{ public static int F(int n) => {calls}; }}";
  }

  /// <summary>Test design 1: a class that names itself with its own type argument is one class.</summary>
  [Test]
  public void RecursionWithTheSameArgument_IsOneClass()
    => AgreesWithDotNet("public sealed class Depth<T> { public int Go(int n) => n < 1 ? 0 : 1 + new Depth<T>().Go(n - 1); } public static class Snippet { public static int F(int n) => new Depth<int>().Go(n); }", 1);

  /// <summary>Test design 2: the limit is 64 instantiations of a definition.</summary>
  [Test]
  public void SixtyFourInstantiations_AreAccepted() => AgreesWithDotNet(Uses(64), 64);

  /// <summary>Test design 2: one more than the limit.</summary>
  [Test]
  public void SixtyFiveInstantiations_AreRefused() => IsRefused(Uses(65), "the instantiations of 'Tag<T>' do not end");

  /// <summary>Test design 2: a type argument of 64 names, and of one more.</summary>
  [Test]
  public void TypeArgumentOfSixtyFourNames_IsAccepted() => AgreesWithDotNet(Uses(1, 63), 1);

  /// <summary>Test design 2: a type argument of 65 names, whatever the number of instantiations.</summary>
  [Test]
  public void TypeArgumentOfSixtyFiveNames_IsRefused() => IsRefused(Uses(1, 64), "the instantiations of 'Tag<T>' do not end");

  /// <summary>Test design 3 and 4: growth in a body, in the type of a field and over two classes, by an array, by the class and by a pair that doubles it.</summary>
  [TestCase("public sealed class Depth<T> { public int Go(int n) => n < 1 ? 0 : new Depth<T[]>().Go(n - 1); }")]
  [TestCase("public sealed class Depth<T> { public int Go(int n) { if (n < 1) return 0; var d = new Depth<Depth<T>>(); return d.Go(n - 1); } }")]
  [TestCase("public sealed class Depth<T> { private Depth<T[]> _next; public int Go(int n) => n; }")]
  [TestCase("public sealed class Depth<T> { public int Go(int n) => n < 1 ? 0 : new Other<T[]>().Go(n - 1); } public sealed class Other<T> { public int Go(int n) => new Depth<T>().Go(n); }", "Other")]
  [TestCase("public sealed class Pair<A, B> { public int V; } public sealed class Depth<T> { public int Go(int n) => n < 1 ? 0 : new Depth<Pair<T, T>>().Go(n - 1); }")]
  public void InstantiationsThatDoNotEnd_AreRefused(string types, string named = "Depth")
    => IsRefused($"{types} public static class Snippet {{ public static int F(int n) => new Depth<int>().Go(n); }}", $"the instantiations of '{named}<T>' do not end");

}
