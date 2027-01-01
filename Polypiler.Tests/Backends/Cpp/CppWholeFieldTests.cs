using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppFrameArrayTests;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Fields that are only set to whole numbers and stepped, which are <c>f64</c> in the IR and <c>std::int64_t</c> in C++ (#4599).
/// Every module is run by the interpreter before and after; the C++ is compiled and run in
/// <c>tests/features/lang/cpp/be-cpp-whole-numbers.feature</c>.
/// </summary>
[TestFixture]
public sealed class CppWholeFieldTests {

  /// <summary>A reader of a table: the statements of the constructor and of the method that gives a number.</summary>
  private static IrModule Reader(string made, string next, string more = "") {
    var imported = JavaScriptFrontend.Import("m.js", $$"""
      const T = [3, 1, 4, 1, 5, 9];
      class Reader {
        /** @param {int32} n */
        constructor(n) { /** @type {int32} */ this._n = n; this._pos = 0; this._other = 0; {{made}} }
        next() { {{next}} }
        {{more}}
      }
      /** @param {int32} n */
      export function f(n) { const r = new Reader(n); let s = 0; for (let i = 0; i < 4; i++) s = s * 10 + r.next(); return s; }
      """);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    return imported.Module!;
  }

  private static string Ran(IrModule module, int n) {
    var ran = IrInterpreter.Run(module, module.Functions.Any(function => function.Name == "f") ? "f" : "F", [IrValue.Of(IrType.I32, n)]);
    return $"{ran.Outcome} {ran.Value} {ran.Trap}";
  }

  /// <summary>The names of the fields that are integers behind the pass; the results stay those of before, here and behind the whole legalization.</summary>
  private static string Integers(IrModule module) {
    var changed = CppWholeFields.Run(module, out var fields);
    Assert.That(IrVerifier.Verify(changed), Is.Empty);
    var legalized = Legalize(module, CppProfile.Cpp20);
    for (var n = -1; n <= 9; ++n) {
      Assert.That(Ran(changed, n), Is.EqualTo(Ran(module, n)), $"f({n})");
      Assert.That(Ran(legalized, n), Is.EqualTo(Ran(module, n)), $"f({n}) legalized");
    }

    if (fields.Count == 0)
      Assert.That(changed, Is.SameAs(module));
    Assert.That(changed.Types.OfType<IrClassType>().SelectMany(type => type.Fields).Count(field => field.Type == IrType.I64), Is.EqualTo(fields.Count));
    return string.Join(" ", fields.Select(field => field.Name).Order(StringComparer.Ordinal));
  }

  /// <summary>Test design 1 to 3: what a field may be given and stay whole.</summary>
  [TestCase("", "if (this._pos >= T.length) this._pos = 0; return T[this._pos++];", "_pos")]
  [TestCase("this._pos = T.length;", "return T[--this._pos];", "_pos")]
  [TestCase("this._pos = this._n;", "return T[this._pos++];", "_pos")]
  [TestCase("", "const v = T[this._pos]; this._pos += 16; return v;", "_pos")]
  [TestCase("", "const v = T[this._pos]; this._pos -= 16; return v;", "_pos")]
  [TestCase("", "const v = T[this._pos]; this._pos = 1 + this._pos; return v;", "_pos")]
  [TestCase("", "this._pos = this._n > 3 ? 1 : this._pos + 1; return T[this._pos];", "_pos")]
  [TestCase("", "this._other = this._pos; this._pos = this._other + 1; return T[this._pos];", "_other _pos")]
  [TestCase("", "let p = this._pos; p = p + 2; this._pos = p; return T[p];", "_pos")]
  [TestCase("this._pos = 4294967295;", "this._pos++; this._pos = this._pos > 9 ? 0 : 1; return T[this._pos];", "_pos")]
  public void AFieldOfWholeNumbers_IsAnInteger(string made, string next, string expected)
    => Assert.That(Integers(Reader(made, next)), Is.EqualTo(expected));

  /// <summary>Test design 2, 4 and 5: a value that need not be whole or close to zero, and a field nothing would gain from.</summary>
  [TestCase("", "const v = T[this._pos]; this._pos += 17; return v;")]
  [TestCase("", "const v = T[this._pos]; this._pos -= 17; return v;")]
  [TestCase("", "const v = T[this._pos]; this._pos = this._pos + this._n; return v;")]
  [TestCase("", "const v = T[this._pos]; this._pos = this._n - this._pos; return v;")]
  [TestCase("this._pos = 4294967296;", "this._pos++; this._pos = this._pos > 9 ? 0 : 1; return T[this._pos];")]
  [TestCase("this._pos = 0.5;", "this._pos++; return T[this._pos | 0];")]
  [TestCase("this._pos = -0;", "return T[this._pos++];")]
  [TestCase("", "this._pos++; this._pos = this._pos / 2; return T[this._pos | 0];")]
  [TestCase("", "this._pos++; this._pos = this._pos * 2; return T[this._pos % 6];")]
  [TestCase("", "this._pos++; this._pos = this._n > 3 ? 0.5 : this._pos; return T[this._pos | 0];")]
  [TestCase("", "let p = this._pos; p = p / 2; this._pos = p; this._pos++; return T[this._pos | 0];")]
  [TestCase("", "return this._pos++;")]
  [TestCase("this._pos = 2;", "return T[this._pos];")]
  public void AFieldOfAnythingElse_StaysADouble(string made, string next)
    => Assert.That(Integers(Reader(made, next)), Is.Empty);

  [Test]
  public void AFieldGivenAParameter_StaysADouble()
    => Assert.That(Integers(Reader("", "this.seek(this._n / 2); return T[this._pos++ | 0];", "seek(p) { this._pos = p; }")), Is.Empty);

  /// <summary>Test design 4: what writes a variable or a field without a statement that shows it, and a class whose fields others name.</summary>
  [TestCase("_pos = _pos + 1; return _t[(int)_pos];", "_pos")]
  [TestCase("double q; _pos = (q = _pos) + 1; return _t[(int)_pos] + (int)q;", "_pos")]
  [TestCase("double p = _pos; Func<int> g = () => _t[(int)p]; _pos = p + 1; return g();", "_pos")]
  [TestCase("Action g = () => _pos = _pos + 1; g(); return _t[(int)_pos];", "_pos")]
  [TestCase("Func<double, double> g = x => x + 0.5; _pos = g(_pos); _pos = _pos + 1; return _t[(int)_pos];", "")]
  [TestCase("Action<double> g = x => _pos = x; g(0.5); _pos = _pos + 1; return _t[(int)_pos];", "")]
  [TestCase("Action g = () => _pos = 0.5; g(); _pos = _pos + 1; return _t[(int)_pos];", "")]
  [TestCase("Bump(ref _pos); _pos = _pos + 1; return _t[(int)_pos];", "")]
  [TestCase("double p = _pos; Bump(ref p); _pos = p; _pos = _pos + 1; return _t[(int)_pos];", "")]
  [TestCase("foreach (var x in new double[] { 1, 0.5 }) { _pos = x; _pos = _pos + 1; } return _t[(int)_pos];", "")]
  [TestCase("double p = _pos; var s = _t[(int)p++]; _pos = p; _pos = _pos + 1; return s;", "")]
  [TestCase("float h = 1; _pos = h; _pos = _pos + 1; return _t[(int)_pos];", "")]
  public void AFieldWrittenOutOfSight_StaysADouble(string body, string expected) {
    var module = ImportCSharp($$"""
      using System;
      public sealed class Reader {
        private double _pos;
        private static readonly int[] _t = { 3, 1, 4, 1, 5, 9 };
        private static void Bump(ref double x) => x += 0.5;
        public int Next() { {{body}} }
      }
      public record Kept(double Pos);
      public static class Program { public static int F(int n) { var r = new Reader(); var k = new Kept(n); return r.Next() * 10 + r.Next() + (int)k.Pos; } }
      """);
    Assert.That(Integers(module), Is.EqualTo(expected));
  }

  /// <summary>Test design 4: a caller of the module may give a public field any number.</summary>
  [Test]
  public void AFieldCallersMayWrite_StaysADouble() {
    var module = JavaScriptFrontend.Import("m.js", "const T = [3, 1, 4]; export class R { constructor() { this.pos = 0; } next() { return T[this.pos++]; } } /** @param {int32} n */ export function f(n) { return new R().next() + n; }").Module!;
    Assert.That(Integers(module), Is.Empty);
  }

  /// <summary>Test design 7.</summary>
  [TestCase("O0030", "double pos{};")]
  [TestCase("O0001", "std::int64_t pos{};")]
  public void TheField_IsAnIntegerWithO0030(string disabled, string expected) {
    var passes = new TargetPassOptions { Disabled = new HashSet<string> { disabled } };
    var module = CppEmitter.Legalize(Reader("", "if (this._pos >= T.length) this._pos = 0; return T[this._pos++];"), () => PrecomputedImplementations.Module, CppProfile.Cpp20, passes: passes);
    Assert.That(CppEmitter.Emit(module, CppProfile.Cpp20)[0].Content, Does.Contain(expected));
  }

  /// <summary>A step that is only read as a double gives the number of the integer.</summary>
  [Test]
  public void AStepReadAsADouble_IsConverted() {
    var module = Reader("", "const v = T[this._pos]; return v + this._pos++ / 4;");
    Assert.That(Integers(module), Is.EqualTo("_pos"));
    Assert.That(Source(Legalize(module, CppProfile.Cpp20), CppProfile.Cpp20), Does.Contain("static_cast<double>(ply_post_inc(this->pos))"));
  }

}
