using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Steps of fields of <c>this</c> whose value is used, <c>this._data[this._pos++]</c>, and <c>Array.MaxLength</c>
/// (#3093): what the imported module computes, the fields included, against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpFieldStepTests {

  private static IrModule AgreesWithDotNet(string source, params int[] starts) {
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var start in starts) {
      var call = new PrototypeCall("F", [start]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  /// <summary>A reader whose method <c>G</c> steps its fields; <c>F</c> gives its result and all it leaves behind, also where it throws.</summary>
  private static string Source(string members) => $$"""
    using System;
    public static class Snippet {
      private sealed class Reader {
        private readonly byte[] _d; public int _p; public int Q { get; set; } public int[] O; private static int _s = 2;
        public Reader(byte[] d, int p) { this._d = d; this._p = p; this.Q = 1; this.O = new int[4]; }
        private static int Pair(int a, int b) => a * 100 + b;
        private int Peek() => this._p * 10;
        private int Read() { this._p += 2; return this._p; }
        {{members}}
        public string Left() => this._p + " " + this.Q + " " + this.O[0] + " " + this.O[1] + " " + this.O[2] + " " + this.O[3] + " " + _s;
        public void Reset() { _s = 2; }
      }
      public static string F(int k) { var x = new Reader(new byte[] { 3, 1, 4, 1, 5, 9, 2, 6 }, k); x.Reset(); var r = -1; try { r = x.G(); } catch (Exception) { r = -2; } return r + " " + x.Left(); }
    }
    """;

  private static string G(string body) => $"public int G() {{ {body} }}";

  /// <summary>Test design 1: each step in each statement it may stand in, with and without <c>this</c>.</summary>
  [TestCase("return this._p++;"), TestCase("return ++this._p;"), TestCase("return _p--;"), TestCase("return --_p;"), TestCase("return this._d[this._p++];"), TestCase("return _d[++_p];"), TestCase("return this.Q++ * 10 + this.Q;")]
  [TestCase("var b = this._d[this._p++]; return b * 10 + this._d[this._p];"), TestCase("int a = _d[_p++], b = _d[_p++]; return a * 10 + b;"), TestCase("int b; b = _d[_p++]; return b;"), TestCase("if (_d[_p++] > 2) return 1; else if (_d[_p++] > 2) return 2; return 3;")]
  [TestCase("switch (_d[_p++]) { case 1: return 10; case 4: return 20; default: return 30; }"), TestCase("Pair(_p++, 2); return 5;"), TestCase("_ = _d[_p++]; return 5;"), TestCase("for (var i = _p++; i < 6; O[i & 3] = Q++) i++; return _p;")]
  [TestCase("this._p++; ++this.Q; this.O[1]++; this.O[this._p++ & 3]++; return 1;"), TestCase("for (var i = 0; i < 3; ++i, ++this._p) Q += _p; return 1;"), TestCase("Func<int> f = () => this._d[this._p++]; return f() * 10 + f();")]
  public void Step_IsTakenOnce(string body) => AgreesWithDotNet(Source(G(body)), 0, 1, 2);

  /// <summary>Test design 1: an expression body, with and without a value.</summary>
  [TestCase("public int G() => this._d[this._p++];")]
  [TestCase("private void Put(int v) => this.O[this._p++] = v; public int G() { Put(7); this.Put(8); return this._p; }")]
  public void ExpressionBody_TakesTheStep(string members) => AgreesWithDotNet(Source(members), 0, 1, 3);

  /// <summary>Test design 1: a step that is the whole statement keeps no value.</summary>
  [Test]
  public void Statement_MakesNoTemporary()
    => Assert.That(AgreesWithDotNet(Source(G("this._p++; --this.Q; return 1;")), 0).Functions.Single(function => function.Name.EndsWith("G", StringComparison.Ordinal)).Locals, Is.Empty);

  /// <summary>Test design 2: a generic class, at two types.</summary>
  [Test]
  public void GenericClass_StepsAsInDotNet() {
    AgreesWithDotNet("public sealed class Ring<T> { private T[] _items; private int _n; public Ring(int n) { this._items = new T[n]; } public void Add(T x) { this._items[this._n++] = x; } public T Take() { return this._items[--this._n]; } } public static class Snippet { public static long F(int n) { var a = new Ring<long>(4); var b = new Ring<byte>(3); a.Add(n); a.Add(7); b.Add(9); return a.Take() * 100 + a.Take() * 10 + b.Take(); } }", 2, 5);
  }

  /// <summary>Test design 2 and 3: each number type at its ends, where the step wraps around and where it traps.</summary>
  [TestCase("byte"), TestCase("sbyte"), TestCase("short"), TestCase("ushort"), TestCase("int"), TestCase("uint"), TestCase("long"), TestCase("ulong"), TestCase("char")]
  public void EveryInteger_StepsAsInDotNet(string type)
    => AgreesWithDotNet(Source($$"""
      private {{type}} _h = {{type}}.MaxValue; private {{type}} _l = {{type}}.MinValue;
      public int G() { if (this._p == 0) { this.O[0] = (int)this._h++; this.O[1] = (int)this._h; } else if (this._p == 1) { this.O[0] = (int)--this._l; this.O[1] = (int)this._l; } else { this.O[2] = 1; this.O[0] = checked((int)this._h++); } return 1; }
      """), 0, 1, 2);

  [Test]
  public void Float_StepsAsInDotNet() => AgreesWithDotNet(Source("private double _x = 0.5; public int G() { this._x += this._p; var y = this._x++ * 2; return (int)(y * 10 + this._x * 100); }"), 0, 3);

  /// <summary>Test design 4: the step has happened when the index it gives is outside the array.</summary>
  [TestCase("return _d[_p++];"), TestCase("return _d[--_p];"), TestCase("O[_p++] = 5; return 1;"), TestCase("var i = _p; O[i] = _d[Q++]; return 1;")]
  public void Trap_ComesAfterTheStep(string body) => AgreesWithDotNet(Source(G(body)), -1, 0, 3, 4, 7, 8);

  /// <summary>Test design 5: several steps, and other fields in front of one.</summary>
  [TestCase("O[_p++] = _d[Q++]; return 1;"), TestCase("return Pair(_p++, _p++);"), TestCase("return Pair(_p++, ++Q) + _p;"), TestCase("return _p++ * 100 + _p++ * 10 + _p--;"), TestCase("O[_p++] = _p++; return 1;"), TestCase("return Q << 8 | _p++;"), TestCase("return Q + _s + _d[_p++];"), TestCase("return Pair(_p++, Read()) + Peek();")]
  public void SeveralSteps_RunInOrder(string body) => AgreesWithDotNet(Source(G(body)), 0, 1, 2);

  /// <summary>#3859: a step of a field of another object.</summary>
  [TestCase("var other = new Reader(_d, 2); return other._p++ + _p + other._p * 10;"), TestCase("return new Reader(_d, 2).Q++;")]
  public void StepOfAnotherObject_RunsInFront(string body) => AgreesWithDotNet(Source(G(body)), 0, 1, 2);

  /// <summary>Test design 6: a step taken sometimes or again, and one behind what it could change or what could trap, also of another object.</summary>
  [TestCase("var x = Q > 0 ? _p++ : 0; return x;"), TestCase("return Q > 0 && this._p++ > 0 ? 1 : 0;"), TestCase("do Q++; while (_p++ < 5); return Q;")]
  [TestCase("return _d[_p++] | _d[_p++] << 8;"), TestCase("return _p + _p++;"), TestCase("return Peek() + _p++;"), TestCase("return Read() + this._p++;"), TestCase("_p += _p++; return _p;"), TestCase("O[_p] = _d[_p++]; return 1;")]
  [TestCase("var other = new Reader(_d, 2); return other._p + other._p++;"), TestCase("var other = new Reader(_d, 2); return Q > 0 ? 1 + other._p++ : 0;")]
  public void OtherSteps_AreRefusedByName(string body) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(G(body)));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("a step of a field whose value is used"), string.Join("; ", result.Diagnostics));
  }

  /// <summary>Test design 6: a step of a property with accessors of its own calls them, and stays refused.</summary>
  [Test]
  public void Step_OfAComputedProperty_IsRefused()
    => Assert.That(CSharpFrontend.Import("Snippet.cs", Source("private int Twice { get => this._p * 2; set => this._p = value / 2; } public int G() => this.Twice++;")).Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { CSharpFrontend.Unsupported }));

  /// <summary>Test design 6: a step of a field in a method of a struct writes the struct, so the method is refused.</summary>
  [Test]
  public void Step_InAMethodOfAStruct_IsRefused()
    => Assert.That(CSharpFrontend.Import("Snippet.cs", "public struct Seed { public int State; public int Next() { return this.State++; } } public static class Snippet { public static int F(int n) { var a = new Seed(); a.State = n; return a.Next(); } }").Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains("the method Next of a struct"));

  /// <summary>Test design 7: the longest array .NET makes, compared with and written into a message.</summary>
  [TestCase("return n > Array.MaxLength ? 1 : 0;")]
  [TestCase("return System.Array.MaxLength - n;")]
  [TestCase("return $\"at most {Array.MaxLength}\".Length + (int)((long)n * 8 > Array.MaxLength ? 1 : 2);")]
  public void MaxLength_IsItsValue(string body) => AgreesWithDotNet($"using System; public static class Snippet {{ public static int F(int n) {{ {body} }} }}", 0, 5, 0x7FFFFFC7, 0x7FFFFFC8, int.MaxValue);

  /// <summary>A property of the source by that name is none of <c>Array</c>.</summary>
  [Test]
  public void MaxLength_OfTheSource_IsItsOwn() => AgreesWithDotNet("public static class Snippet { private static class Limits { public static int MaxLength => 12; } public static int F(int n) => Limits.MaxLength + n; }", 1);

  /// <summary>The C# written back compiles and computes the same.</summary>
  [Test]
  public void WrittenBack_ComputesTheSame() {
    var module = AgreesWithDotNet(Source(G("this.O[this._p++] = this._d[this.Q++]; return this._d[this._p++];")), 0);
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    var call = new PrototypeCall("F", [1]);
    Assert.That(GeneratedCSharp.Compile(text, false).Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), text);
  }

}
