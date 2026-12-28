using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Arrays rented from <c>ArrayPool&lt;T&gt;.Shared</c> (#3930), against the C# compiler's build of the same source, which
/// rents them. The sources keep to the contract of the pool: they read what they wrote, and no length of a rented array.
/// </summary>
[TestFixture]
public sealed class CSharpRentedArrayTests {

  private static string Source(string body, string types = "") => $$"""
    using System; using System.Buffers;
    {{types}}
    public static class Snippet {
      private static int Size(int n) => n * 2;
      private static int G(int n) { {{body}} }
      public static int F(int n) {
        try { return G(n); } catch (ArgumentOutOfRangeException) { return -99; } catch (DivideByZeroException) { return -98; }
      }
    }
    """;

  private static string AgreesWithDotNet(string body, string types = "") {
    var source = Source(body, types);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(module.Caveats, Is.EqualTo(new[] { CSharpFrontend.RentedArray }));
    var built = GeneratedCSharp.CompileSource(source);
    var target = CSharpProfile.Parse("net10.0");
    var text = LegalizedCSharp.Emit(module, target)[0].Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);
    var written = GeneratedCSharp.CompileSource(text);
    foreach (var argument in new[] { -1, 0, 1, 2, 5 }) {
      var call = new PrototypeCall("F", [argument]);
      var expected = SpanFixtures.Outcome(built.Method("F"), call);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(expected), call.ToString());
      Assert.That(SpanFixtures.Outcome(written.Method("F"), call), Is.EqualTo(expected), $"{call} as written back\n{text}");
    }

    return text;
  }

  /// <summary>Test design 1: an array rented, used and returned leaves no pool and no <c>try</c>.</summary>
  [TestCase("var a = ArrayPool<int>.Shared.Rent(8); try { a[1] = n; return a[1] + 1; } finally { ArrayPool<int>.Shared.Return(a); }")]
  [TestCase("var a = ArrayPool<int>.Shared.Rent(8); try { a[1] = n; } finally { ArrayPool<int>.Shared.Return(a); } return 3;")]
  [TestCase("var a = ArrayPool<byte>.Shared.Rent(16); a.AsSpan(0, 16).Fill((byte)n); var r = a[3] + a.AsSpan(0, 4).ToArray().Length; ArrayPool<byte>.Shared.Return(a, clearArray: true); return r;")]
  [TestCase("var r = 0; try { r = n; } finally { } return r + ArrayPool<int>.Shared.Rent(2).AsSpan(0, 2).Length;")]
  public void Rented_IsANewArray(string body) => Assert.That(AgreesWithDotNet(body), Does.Not.Contain("Pool").And.Not.Contain("finally"));

  /// <summary>A variable of the block of a <c>try</c> that is left out may have the name of one behind it.</summary>
  [Test]
  public void Block_KeepsItsNames() => AgreesWithDotNet("var a = ArrayPool<int>.Shared.Rent(8); var r = 0; try { var x = n; a[0] = x; r = a[0]; } finally { ArrayPool<int>.Shared.Return(a); } { var x = 5; r += x; } try { var x = 7; r += x; } finally { ArrayPool<int>.Shared.Return(a); } return r;");

  /// <summary>Test design 2 and 3: sizes checked in front and sizes that cannot be negative; where the array goes.</summary>
  [TestCase("var a = ArrayPool<int>.Shared.Rent(n); if (n > 0) a[n - 1] = 4; return n;")]
  [TestCase("var a = ArrayPool<int>.Shared.Rent(Size(n) + 1); a[0] = n; return a[0];")]
  [TestCase("int[] a; a = ArrayPool<int>.Shared.Rent(n + 1); a[n] = 9; return a[n];")]
  [TestCase("var s = new byte[3]; var a = ArrayPool<uint>.Shared.Rent(s.Length); a[2] = 9; return (int)a[2];")]
  [TestCase("Span<ushort> a = ArrayPool<ushort>.Shared.Rent(n).AsSpan(0, n); a.Fill(3); return a.Length == 0 ? 0 : a[0];")]
  [TestCase("var w = new Window(n + 2); w.Put(n); var r = w.Get(); w.Done(); return r;", "public sealed class Window { private readonly short[] _kept; public Window(int size) { this._kept = ArrayPool<short>.Shared.Rent(size); } public void Put(int v) => this._kept[0] = (short)v; public int Get() => this._kept[0]; public void Done() => ArrayPool<short>.Shared.Return(this._kept); }")]
  [TestCase("var a = ArrayPool<bool>.Shared.Rent(4); a[2] = n > 1; return a[2] ? 1 : 0;")]
  [TestCase("var a = ArrayPool<double>.Shared.Rent(4); a[2] = n / 2.0; return (int)(a[2] * 4);")]
  [TestCase("var a = (n > 1 ? ArrayPool<int>.Shared.Rent(4) : new int[4]); a[2] = n; return a[2];")]
  public void Array_HasTheSize(string body, string types = "") => AgreesWithDotNet(body, types);

  /// <summary>Test design 3 and 4: a <c>try</c> that catches, a <c>finally</c> that does more, an exception while the array is rented.</summary>
  [TestCase("var a = ArrayPool<int>.Shared.Rent(8); try { a[0] = 6 / n; return a[0]; } catch (DivideByZeroException) { return -7; } finally { ArrayPool<int>.Shared.Return(a); }")]
  [TestCase("var a = ArrayPool<int>.Shared.Rent(8); var r = 0; try { r = n; } finally { ArrayPool<int>.Shared.Return(a); r += 2; } return r;")]
  [TestCase("var a = ArrayPool<int>.Shared.Rent(8); try { a[0] = 6 / n; return a[0]; } finally { ArrayPool<int>.Shared.Return(a); }")]
  public void Try_KeepsWhatItDoes(string body) => AgreesWithDotNet(body);

  /// <summary>A size that a step behind it in the statement writes is the size before the step.</summary>
  [Test]
  public void Size_IsTakenBeforeAStep() {
    var text = AgreesWithDotNet("var at = n; return Pool.Put(ArrayPool<int>.Shared.Rent(at), at++) * 10 + at;", "public sealed class Pool { public static int Put(int[] a, int v) { a.AsSpan(0, v).Fill(3); return v; } }");
    Assert.That(text, Does.Not.Contain("new int[at]"));
  }

  /// <summary>Test design 5: what stays refused, by name.</summary>
  [TestCase("var pool = ArrayPool<int>.Shared; return pool.Rent(4)[0];", "System.Buffers.ArrayPool<int>")]
  [TestCase("return ArrayPool<int>.Create().Rent(4).Length;", "ArrayPool.Rent")]
  [TestCase("var a = ArrayPool<string>.Shared.Rent(4); return n;", "ArrayPool.Rent of str")]
  [TestCase("return n > 0 && ArrayPool<int>.Shared.Rent(n) is not null ? 1 : 0;", "ArrayPool.Rent of a size that may be negative")]
  [TestCase("ArrayPool<int>.Shared.Return(new int[16]); return n;", "ArrayPool.Return of what is more than a variable or a field")]
  [TestCase("return new Window(n).Get();", "ArrayPool.Rent of a size that may be negative", "public sealed class Window(int size) { private readonly short[] _kept = ArrayPool<short>.Shared.Rent(size); public int Get() => this._kept.Length; }")]
  public void OtherUse_IsRefused(string body, string named, string types = "") {
    var result = CSharpFrontend.Import("Snippet.cs", Source(body, types));
    Assert.That(result.Module, Is.Null);
    Assert.That(string.Join("\n", result.Diagnostics.Select(diagnostic => diagnostic.ToString())), Does.Contain(CSharpFrontend.Unsupported).And.Contain(named));
  }

}
