using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// <c>Array.Resize</c> of a variable, a parameter passed by reference, a field and a row (#3591): what the imported
/// module computes against the C# compiler's build of the same source, and where it tests an array for <c>null</c>.
/// </summary>
[TestFixture]
public sealed class CSharpArrayResizeTests {

  private static string Source(string type, string body, string members) => $$"""
    using System;
    public sealed class Box {
      public {{type}}[] Data = new {{type}}[3];
      public {{type}}[] Late;
      private {{type}}[] _own = new {{type}}[2];
      private {{type}}[] _late;
      private readonly int _size;
      public Box(int size) { ArgumentOutOfRangeException.ThrowIfLessThan(size, -9); this._size = size; this._late = new {{type}}[4]; }
      public int Own(int n) { this._own[1] = ({{type}})5; Array.Resize(ref this._own, n); return this._own.Length * 100 + (int)this._own[1]; }
      public int Kept(int n) { _late[1] = ({{type}})6; Array.Resize(ref _late, n); return _late.Length * 100 + (int)_late[1]; }
      public int Public(int n) { Array.Resize(ref this.Late, n); return this.Late.Length; }
    }
    public static class Snippet {
      static int _calls;
      static int N(int n) { _calls++; return n; }
      {{members}}
      static string Text({{type}}[] a) { if (a == null) return "null"; var s = a.Length + ":"; foreach (var x in a) s += " " + (int)x; return s; }
      static string G({{type}}[] a, {{type}}[] b, int n) { {{body}} return Text(a) + "|" + Text(b); }
      public static string F(int n) { _calls = 0; var a = new {{type}}[] { ({{type}})1, ({{type}})2, ({{type}})3, ({{type}})4 }; var s = ""; try { s = G(a, a, n); } catch (ArgumentOutOfRangeException) { s = "range"; } catch (OverflowException) { s = "overflow"; } catch (NullReferenceException) { s = "null"; } catch (Exception) { s = "trap"; } return s + " " + _calls + Text(a); }
    }
    """;

  private static IrModule AgreesWithDotNet(string type, string body, string members, params int[] numbers) {
    var source = Source(type, body, members);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var number in numbers) {
      var call = new PrototypeCall("F", [number]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static int NullTests(IrModule module, string function)
    => IrTree.Nodes(module.Functions.Single(candidate => candidate.Name == function).Body).OfType<IrIsNull>().Count();

  private static readonly int[] _sizes = [0, 1, 3, 4, 5, 9, -1, int.MinValue];

  /// <summary>Test design 1 and 2: each place, with a size at, just inside and just outside the length.</summary>
  [TestCase("Array.Resize(ref a, n);", ""), TestCase("Grow(ref a, n);", "static void Grow(ref int[] x, int n) => Array.Resize(ref x, n);")]
  [TestCase("a[0] = new Box(1).Own(n);", ""), TestCase("a[0] = new Box(1).Kept(n);", ""), TestCase("a[0] = new Box(1).Public(n);", "")]
  [TestCase("var o = new Box(1); o.Data[2] = 7; Array.Resize(ref o.Data, n); b = o.Data;", ""), TestCase("var o = new Box(1); Array.Resize(ref o.Data, checked(n * 3)); b = o.Data;", ""), TestCase("var o = new Box(1); Array.Resize(ref o.Data, Math.Max(n, o.Data.Length * 2)); b = o.Data;", "")]
  [TestCase("int[][] r = [[1], [2, 3]]; Array.Resize(ref r[1], n); b = r[1];", ""), TestCase("int[][] r = [[1], [2, 3]]; Array.Resize(ref r[n], 5); b = r[0];", "")]
  [TestCase("int[][] r = [[1], [2, 3]]; var i = 0; Array.Resize(ref r[i], 3); b = r[i];", ""), TestCase("for (var i = 0; i < 2; ++i) if (a.Length > 1) Array.Resize(ref a, n);", "")]
  public void Resize_IsThatOfDotNet(string body, string members) => AgreesWithDotNet("int", body, members, _sizes);

  /// <summary>Test design 3: the array another name holds is written on only where the length stays.</summary>
  [Test]
  public void SecondName_KeepsTheOldArray() => AgreesWithDotNet("int", "Array.Resize(ref a, n); a[0] = 9;", "", 0, 3, 4, 5);

  /// <summary>Test design 4: <c>null</c> becomes a new array.</summary>
  [TestCase("a = null; Array.Resize(ref a, n);", ""), TestCase("Grow(null, n);", "static void Grow(int[] x, int n) { Array.Resize(ref x, n); _calls = x.Length; }")]
  [TestCase("var o = new Box(1); Array.Resize(ref o.Late, n); b = o.Late;", ""), TestCase("var o = new Box(1); o.Data = null; Array.Resize(ref o.Data, checked(n * 3)); b = o.Data;", "")]
  public void Null_BecomesANewArray(string body, string members) => AgreesWithDotNet("int", body, members, _sizes);

  /// <summary>Test design 2: the size is evaluated once, after the place and before the array is read.</summary>
  [TestCase("Array.Resize(ref a, N(n));"), TestCase("Array.Resize(ref a, n++); b = [n];"), TestCase("Array.Resize(ref a, (a = [7, 8]).Length + n);")]
  [TestCase("int[][] r = [[1], [2, 3]]; var s = r[1].Length; Array.Resize(ref r[0], s); b = r[0];"), TestCase("var o = new Box(1); o = null; Array.Resize(ref o.Data, 9 / n);")]
  public void Size_IsEvaluatedOnce(string body) => AgreesWithDotNet("int", body, "", 0, 1, 4, 5);

  /// <summary>Test design 6: each element type.</summary>
  [TestCase("byte"), TestCase("sbyte"), TestCase("char"), TestCase("short"), TestCase("ushort"), TestCase("uint"), TestCase("long"), TestCase("ulong"), TestCase("float"), TestCase("double")]
  public void EveryElement_IsKept(string type) => AgreesWithDotNet(type, "Array.Resize(ref a, n);", "", 0, 3, 4, 6);

  /// <summary>Test design 5: an array the source shows is there is not tested for <c>null</c>.</summary>
  [TestCase("var x = new int[2]; Array.Resize(ref x, n); b = x;"), TestCase("int[] x; x = [1, 2]; Array.Resize(ref x, n); b = x;"), TestCase("var x = new[] { 1, 2 }; Array.Resize(ref x, n); b = x;"), TestCase("int[] x = { 1, 2 }; Array.Resize(ref (x), n); b = x;")]
  [TestCase("var x = n > 2 ? new int[2] : (new int[3]); Array.Resize(ref x, n); b = x;"), TestCase("var x = a[..2]; Array.Resize(ref x, n); b = x;"), TestCase("var x = a.AsSpan().ToArray(); Array.Resize(ref x, n); b = x;")]
  [TestCase("Array.Resize(ref a, a.Length * n);"), TestCase("Array.Resize(ref a, checked(a.Length + n));"), TestCase("while (a.Length > 99) _calls++; Array.Resize(ref a, n);"), TestCase("int l = a.Length, k; { k = l; } Array.Resize(ref a, n + k);"), TestCase("Array.Resize(ref a, Math.Max(n, (int)(a.Length * 2L)));"), TestCase("if (n > a.Length) Array.Resize(ref a, n);"), TestCase("if (n > 1 && n != a.Length) { Array.Resize(ref a, n); }")]
  [TestCase("if (a.Length == n) return \"same\"; _calls = 3; Array.Resize(ref a, n);"), TestCase("var l = a.Length; Array.Resize(ref a, n + l);"), TestCase("_calls = a.Length; Array.Resize(ref a, n);"), TestCase("while (a.Length < n) Array.Resize(ref a, a.Length + 1);"), TestCase("while (a.Length < n) { Array.Resize(ref a, n); }")]
  public void ArrayThatIsThere_IsNotTested(string body)
    => Assert.That(NullTests(AgreesWithDotNet("int", body, "", 0, 1, 4, 5), "G"), Is.Zero, body);

  /// <summary>Test design 5: <c>??</c> tests its left side, and nothing tests what it makes.</summary>
  [Test]
  public void Coalesced_IsTestedOnce()
    => Assert.That(NullTests(AgreesWithDotNet("int", "var x = a ?? new int[2]; Array.Resize(ref x, n); b = x;", "", 0, 4, 5), "G"), Is.EqualTo(1));

  /// <summary>Test design 5: an array that may be <c>null</c> is tested, as a read of its length would trap.</summary>
  [TestCase("Array.Resize(ref a, n);"), TestCase("Array.Resize(ref a, n > 3 ? a.Length : 2);"), TestCase("if (n > 3 || a.Length > 9) Array.Resize(ref a, n);"), TestCase("if (a.Length > 1) { a = null; Array.Resize(ref a, n); }")]
  [TestCase("var x = b; Array.Resize(ref x, n); b = x;"), TestCase("Set(out var x); Array.Resize(ref x, n); b = x;"), TestCase("int k; k = 2; Array.Resize(ref a, n + k);"), TestCase("var x = new int[2]; x = b; Array.Resize(ref x, n); b = x;"), TestCase("var x = new int[2]; Set(out x); Array.Resize(ref x, n); b = x;"), TestCase("var x = new int[2]; (x, _calls) = (b, 1); Array.Resize(ref x, n); b = x;")]
  [TestCase("var x = n > 2 ? b : new int[3]; Array.Resize(ref x, n); b = x;"), TestCase("var x = Same(b); Array.Resize(ref x, n); b = x;"), TestCase("if (b.Length > 1) Array.Resize(ref a, n);"), TestCase("while (a.Length > n) { _calls++; if (_calls > 1) break; a = Same(a); Array.Resize(ref a, n); }"), TestCase("_calls = a.Length; for (var i = 0; i < 2; ++i) { Array.Resize(ref a, n); a = null; }")]
  public void ArrayThatMayBeNull_IsTested(string body)
    => Assert.That(NullTests(AgreesWithDotNet("int", body, "static int[] Same(int[] x) => x; static void Set(out int[] x) => x = null;", 0, 1, 4, 5), "G"), Is.GreaterThan(0), body);

  /// <summary>Test design 5: a field no other code writes is there where every write and the constructors make an array.</summary>
  [TestCase("private int[] _a = new int[2];", "", 0), TestCase("private int[] _a;", "this._a = new int[2];", 0), TestCase("private int[] _a;", "ArgumentOutOfRangeException.ThrowIfNegative(n); _a = [1, 2];", 0), TestCase("private int[] _a = [], _b;", "_b = _a;", 0)]
  [TestCase("private int[] _a;", "", 1), TestCase("public int[] _a = new int[2];", "", 1), TestCase("private int[] _a = new int[2];", "this._a = null;", 1), TestCase("private int[] _a;", "if (n > 1) this._a = new int[2];", 1), TestCase("private int[] _a;", "this.Grow(n); this._a = new int[2];", 1)]
  public void Field_IsTestedWhereItMayBeNull(string field, string constructor, int tests) {
    var source = $$"""
      using System;
      public sealed class Buffer {
        {{field}}
        public Buffer(int n) { {{constructor}} }
        public void Grow(int n) => Array.Resize(ref this._a, n);
        public int Length => this._a.Length;
      }
      public static class Snippet { public static int F(int n) { var b = new Buffer(n); b.Grow(n); return b.Length; } }
      """;
    var module = PrototypeFixture.Import("Snippet.cs", source);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var number in new[] { 0, 2, 5 })
      Assert.That(PrototypeFixture.InterpretedOutcome(module, new("F", [number])), Is.EqualTo(built.Outcome(new("F", [number]))));

    var grow = module.Types.OfType<IrClassType>().SelectMany(type => type.Methods).Single(method => method.Name == "Grow");
    Assert.That(NullTests(module, grow.Function), Is.EqualTo(tests));
  }

  /// <summary>Test design 5: constructors and accessors that may leave the field empty.</summary>
  [TestCase("private int[] _a; public Buffer(int n) { if (n > 3) return; this._a = new int[2]; }", "", 1), TestCase("private int[] _a; public Buffer(int n) { if (n > 99) throw new InvalidOperationException(); this._a = new int[2]; }", "", 0)]
  [TestCase("private int[] _a; public Buffer(int n) : this() { } private Buffer() { this._a = new int[1]; }", "", 1), TestCase("private int[] _a; public Buffer(int n) => this._a = new int[1];", "", 1)]
  [TestCase("private int[] _a = new int[2]; public Buffer(int n) { } public void Drop() => this._a = null; private int Next { get { this.Drop(); return 3; } }", "var l = this._a.Length; l = this.Next; ", 1)]
  [TestCase("private int[] _a = new int[2]; public Buffer(int n) { } public void Drop() => this._a = null; public int Count { get; set; }", "var l = this._a.Length; l = this.Count; ", 0)]
  public void FieldLeftEmpty_IsTested(string members, string before, int tests) {
    var source = $$"""
      using System;
      public sealed class Buffer {
        {{members}}
        public void Grow(int n) { {{before}}Array.Resize(ref this._a, n); }
        public int Length => this._a.Length;
      }
      public static class Snippet { public static int F(int n) { var b = new Buffer(n); b.Grow(n); return b.Length; } }
      """;
    var module = PrototypeFixture.Import("Snippet.cs", source);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var number in new[] { 0, 2, 5 })
      Assert.That(PrototypeFixture.InterpretedOutcome(module, new("F", [number])), Is.EqualTo(built.Outcome(new("F", [number]))));

    var grow = module.Types.OfType<IrClassType>().SelectMany(type => type.Methods).Single(method => method.Name == "Grow");
    Assert.That(NullTests(module, grow.Function), Is.EqualTo(tests));
  }

  /// <summary>Test design 1: the C# written back compiles and computes the same.</summary>
  [Test]
  public void WrittenBack_ComputesTheSame() {
    var module = AgreesWithDotNet("byte", "Array.Resize(ref a, n);", "", 2);
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    var call = new PrototypeCall("F", [6]);
    Assert.That(GeneratedCSharp.Compile(text, false).Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), text);
  }

  /// <summary>Test design 2: a size the source shows is not negative is not checked, any other is.</summary>
  [TestCase("6", 0), TestCase("(b.Length)", 0), TestCase("Math.Max(n, 0)", 0), TestCase("Math.Max(b.Length, n)", 0), TestCase("Math.Min(b.Length, 2)", 0), TestCase("n", 1), TestCase("Math.Max(n, -n)", 1), TestCase("Math.Min(b.Length, n)", 1), TestCase("Math.Min(n, 3)", 1), TestCase("Math.Clamp(n, 1, 3)", 1), TestCase("Math.Abs(n)", 1), TestCase("Math.BigMul(n, 1) > 3 ? n : 2", 1)]
  public void Size_IsCheckedWhereItMayBeNegative(string size, int checks) {
    var module = AgreesWithDotNet("int", $"Array.Resize(ref a, {size});", "", -2, 0, 3, 5);
    Assert.That(IrTree.Nodes(module.Functions.Single(function => function.Name == "G").Body).OfType<IrNew>().Count(), Is.EqualTo(checks));
  }

  /// <summary>Test design 7: what stays refused, by name.</summary>
  [TestCase("var r = new bool[3]; Array.Resize(ref r, n);", "Array.Resize of bool[]"), TestCase("var r = new string[] { \"a\" }; Array.Resize(ref r, n);", "Array.Resize of string[]"), TestCase("var r = new (int, int)[2]; Array.Resize(ref r, n);", "Array.Resize of (int, int)[]"), TestCase("int[][] r = [a, b]; Array.Resize(ref r, n);", "Array.Resize of int[][]")]
  [TestCase("Array.Resize(ref _table, n);", "an assignment to the array field _table"), TestCase("var o = new Box(1); Array.Resize(ref o.Data, N(n));", "Array.Resize of an array in another object with a size that has an effect"), TestCase("int[][] r = [a, b]; Array.Resize(ref r[0], n++);", "Array.Resize of an array in another object with a size that has an effect")]
  [TestCase("for (var i = 0; i < 2; Array.Resize(ref a, n)) ++i;", "Array.Resize as the step of a for"), TestCase("Array.Resize(newSize: n, array: ref a);", "Array.Resize with named arguments")]
  public void OtherForms_AreRefusedByName(string body, string message) {
    var result = CSharpFrontend.Import("Snippet.cs", Source("int", body, "static int[] _table = new int[4];"));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.StartsWith(CSharpFrontend.Unsupported).And.Some.Contains(message), string.Join("; ", result.Diagnostics));
  }

}
