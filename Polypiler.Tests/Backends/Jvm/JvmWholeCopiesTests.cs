using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using Polypiler.Tests.Optimize;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The copies of public functions that take whole numbers as integers (#3957). The oracles are the interpreter on the
/// module before the pass, and java.
/// </summary>
[TestFixture]
public sealed class JvmWholeCopiesTests {

  private const string Sum = "/** @param {Int32Array} a @param {number} n */ export function sum(a, n) { let t = 0; for (let i = 0; i < n; i += 2) t = (t * 31 + a[i]) | 0; return t; } ";

  private static readonly int[] _arguments = [0, 1, 2, 5, 8];

  private static IrModule Script(string source) {
    var imported = JavaScriptFrontend.Import("Copied.mjs", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    return imported.Module! with { Name = "Copied" };
  }

  private static IrModule Legalized(IrModule module, TargetPassOptions? passes = null) {
    var legalized = JvmEmitter.Legalize(module, () => PrecomputedImplementations.Module, passes: passes);
    Assert.That(IrVerifier.Verify(legalized), Is.Empty);
    return legalized;
  }

  /// <summary>The functions of a module that take or give a number, with what they take behind the first <paramref name="skip"/> parameters.</summary>
  private static string Signatures(IrModule module, string name)
    => string.Join(" ", module.Functions.Where(function => function.Name.StartsWith(name, StringComparison.Ordinal)).Select(function => $"{function.Name}({string.Join(",", function.Parameters.Where(parameter => parameter.Type.IsNumeric).Select(parameter => parameter.Type))})")).ToLowerInvariant();

  private static IrModule Same(IrModule module) {
    var legalized = Legalized(module);
    foreach (var n in _arguments)
      Assert.That(FloatCountersTests.Called(legalized, "f", n), Is.EqualTo(FloatCountersTests.Called(module, "f", n)), $"n = {n}");
    return legalized;
  }

  /// <summary>Test design 1 and 3: the calls that pass whole numbers go to a copy, and one with a fraction leaves none.</summary>
  [TestCase("return sum(T, T.length - 1);", "sum(f64) sum$whole(i32)")]
  [TestCase("return sum(T, T.length - 1) + sum(T, n);", "sum(f64) sum$whole(i32)")]
  [TestCase("return sum(T, T.length / 2);", "sum(f64)")]
  [TestCase("return n;", "sum(f64)")]
  public void ACallWithWholeNumbers_GoesToACopy(string body, string signatures) {
    var module = Script("const T = new Int32Array([3, 1, 4, 1, 5, 9, 2, 6, 5]); " + Sum + $"export function f(n) {{ n = n | 0; {body} }}");
    Assert.That(Signatures(Same(module), "sum"), Is.EqualTo(signatures));
  }

  /// <summary>Test design 3: what others give a public function does not reach the copies: it calls the functions behind it itself.</summary>
  [Test]
  public void APublicFunction_HandsOnToFunctions() {
    var legalized = Same(Script("const T = new Int32Array([3, 1, 4, 1, 5, 9, 2, 6, 5]); function at(i) { return i < T.length ? T[i] : 0; } "
      + "export function walk(n) { let t = 0; for (let i = 0; i < n; i += 2) t = (t * 31 + at(i + n)) | 0; return t; } export function f(n) { n = n | 0; return walk(T.length - 4) + n; }"));
    Assert.That(Signatures(legalized, "walk"), Is.EqualTo("walk(f64) walk$whole(i32)"));
    Assert.That(Signatures(legalized, "at"), Is.EqualTo("at(f64) at$whole(i64)"));
    string[] Called(string function) => [.. IrTree.Nodes(legalized.Functions.Single(candidate => candidate.Name == function).Body).OfType<IrCall>().Select(call => call.Function).Distinct()];
    Assert.That(Called("walk"), Does.Contain("at").And.Not.Contain("at$whole"));
    Assert.That(Called("walk$whole"), Does.Contain("at$whole").And.Not.Contain("at"));
  }

  /// <summary>Test design 1: a method called on the caller's own object has one, and keeps the object as its first parameter.</summary>
  [Test]
  public void AMethodOfTheOwnObject_HasACopy() {
    var legalized = Same(Script("class Reader { constructor() { this.data = new Int32Array([3, 1, 4, 1, 5, 9]); } /** @param {number} p */ at(p) { return this.data[p] | 0; } "
      + "sum() { let t = 0; for (let p = 0; p < this.data.length; p += 2) t = (t * 31 + this.at(p)) | 0; return t; } } export function f(n) { n = n | 0; return new Reader().sum() + n; }"));
    var copy = legalized.Functions.Single(function => function.Name.Contains("$whole", StringComparison.Ordinal));
    Assert.That((copy.IsPublic, copy.Parameters.Count, copy.Parameters[1].Type), Is.EqualTo((false, 2, IrType.I32)));
  }

  private const string Finder = "const T = new Int32Array([3, 1, 4, 1, 5, 9, 2, 6, 5]); class Finder { constructor(k) { this.k = k | 0; } /** @param {number} p */ at(p) { if (p > 7) throw new Error('far'); let t = this.k; for (let i = 0; i < p; ++i) t = (t * 31 + T[i]) | 0; return t; } } ";

  /// <summary>#4225, test design 1: an object the caller has just made is there for sure, in a variable that holds nothing else or in none.</summary>
  [TestCase("const finder = new Finder(n); return finder.at(T.length - 3);")]
  [TestCase("return new Finder(n).at(T.length - 3);")]
  [TestCase("let t = 0; for (let i = 0; i < 3; ++i) { const finder = new Finder(i); t = (t * 7 + finder.at(T.length - 3 - i)) | 0; } return t;")]
  [TestCase("let t = 0; { const finder = new Finder(n); t = finder.at(T.length - 3); } { const finder = new Finder(2); t = (t + finder.at(T.length - 4)) | 0; } return t;")]
  [TestCase("const finder = new Finder(n); let t = 0; [1, 2, 3].forEach(x => { t = (t * 7 + finder.k + x) | 0; }); return t + finder.at(T.length - 5);")]
  [TestCase("const finder = new Finder(n); let t = 1; try { t = finder.at(T.length - 3); t = finder.at(T.length - 1); } catch (e) { t = -t; } return t;")]
  [TestCase("const finder = new Near(n); return finder.at(T.length - 3) + finder.near();")]
  public void AMethodOfAnObjectTheCallerMade_HasACopy(string body) {
    var legalized = Same(Script(Finder + $"class Near extends Finder {{ constructor(k) {{ super(k + 1); }} near() {{ return this.k; }} }} export function f(n) {{ n = n | 0; {body} }}"));
    Assert.That(legalized.Functions.Any(function => function.Name == "at$whole"), Is.True);
  }

  /// <summary>#4225, test design 2: an object that may be missing, or that comes from elsewhere, is asked for its method, which java checks.</summary>
  [TestCase("", "let finder = null; if (n > 1) finder = new Finder(n); return finder.at(T.length - 3);", TestName = "AnObjectThatMayBeMissing")]
  [TestCase("", "let finder = new Finder(n); if (n > 1) finder = new Finder(3); return finder.at(T.length - 3);", TestName = "AVariableAssignedAgain")]
  [TestCase("/** @param {Finder} finder */ function ask(finder) { return finder.at(T.length - 3); }", "return ask(new Finder(n));", TestName = "AParameter")]
  [TestCase("class Holder { constructor(n) { this.finder = new Finder(n); } }", "const holder = new Holder(n); return holder.finder.at(T.length - 3);", TestName = "AField")]
  [TestCase("", "const finder = new Finder(n); let t = 0; [1, 2, 3].forEach(x => { t = (t * 7 + finder.at(T.length - 3)) | 0; }); return t;", TestName = "ACallInAClosure")]
  [TestCase("", "const finders = [new Finder(n), new Finder(2)]; return finders[1].at(T.length - 3);", TestName = "AnElement")]
  [TestCase("class Other extends Finder { constructor(k) { super(k); } /** @param {number} p */ at(p) { return p | 0; } }", "const finder = new Finder(n), other = new Other(n); return finder.at(T.length - 3) + other.at(T.length - 4);", TestName = "AnOverriddenMethod")]
  public void AMethodOfAnotherObject_HasNoCopy(string more, string body) {
    var module = Script($"{Finder}{more} export function f(n) {{ n = n | 0; {body} }}");
    Assert.That(Same(module).Functions.Any(function => function.Name.Contains("at$whole", StringComparison.Ordinal)), Is.False);
  }

  /// <summary>#4225, test design 2: a fraction another caller passes to its object leaves the calls of the class itself their copy.</summary>
  [Test]
  public void AFractionFromOutside_LeavesTheCopyToTheClass() {
    var legalized = Same(Script(Finder.Replace("at(p) {", "at(p) { if (p === 6) return this.at(T.length - 5);", StringComparison.Ordinal).Replace("} } ", "} all() { return this.at(T.length - 3); } } ", StringComparison.Ordinal)
      + "export function f(n) { n = n | 0; const finder = new Finder(n); return (finder.all() + finder.at(n / 2)) | 0; }"));
    Assert.That(Signatures(legalized, "at$whole"), Is.EqualTo("at$whole(i32)"));
    var calls = IrTree.Nodes(legalized.Functions.Single(function => function.Name == "f").Body).ToList();
    Assert.That(calls.OfType<IrMethodCall>().Any(call => call.Arguments.Count == 1), Is.True);
    Assert.That(calls.OfType<IrCall>().Any(call => call.Function == "at$whole"), Is.False);
  }

  /// <summary>#4225, test design 3: one variable of the name and type that something else gives its value takes the copy from all of them.</summary>
  [TestCase("another object", true)]
  [TestCase("no first value", false)]
  [TestCase("null", false)]
  [TestCase("assignment", false)]
  [TestCase("binding", false)]
  [TestCase("reference", false)]
  [TestCase("lambda parameter", false)]
  [TestCase("caught exception", false)]
  [TestCase("resource", false)]
  [TestCase("sequence", false)]
  [TestCase("element", false)]
  [TestCase("value", false)]
  public void AVariableOfTheSameName_IsAnObjectForSureToo(string kind, bool hasCopy) {
    var module = Script(Finder + "export function f(n) { n = n | 0; const finder = new Finder(n); return finder.at(T.length - 3); }");
    var f = module.Functions.Single(function => function.Name == "f");
    var declared = JvmWordWalk.Statements(f.Body).OfType<IrDeclare>().Single(declare => declare.Initializer is IrNew);
    var (finder, nothing, empty) = (declared.Local, new IrNull(declared.Local.Type), new IrBlock([]));
    var method = module.Types.OfType<IrClassType>().Single().Methods[0];
    IrStmt more = kind switch {
      "another object" => new IrDeclare(finder, declared.Initializer),
      "no first value" => new IrDeclare(finder, null),
      "null" => new IrDeclare(finder, nothing),
      "assignment" => new IrAssign(finder, nothing),
      "binding" => new IrExprStmt(new IrBind(finder, nothing)),
      "reference" => new IrExprStmt(new IrRef(R(finder))),
      "lambda parameter" => new IrExprStmt(new IrLambda(IrType.Function(IrType.Void, finder.Type), [], [finder], [], empty)),
      "caught exception" => new IrTry(empty, [new IrCatch((IrClassType)module.Types.OfType<IrClassType>().Single(), finder, null, empty)], null),
      "resource" => new IrUsing(finder, nothing, method, empty),
      "sequence" => new IrForEachSequence(finder, nothing, empty),
      "element" => new IrForEachCollection(nothing, default, finder, null, empty),
      _ => new IrForEachCollection(nothing, default, null, finder, empty)
    };

    // Only the choice of the copies is asked for: the statement stands where it never runs, and need not make sense there.
    var changed = module with { Functions = [.. module.Functions.Select(function => function == f ? f with { Body = new([.. f.Body.Statements, new IrIf(new IrConst(IrType.Bool, 0), new([more]), null)]) } : function)] };
    Assert.That(JvmWholeCopies.Run(changed, null).Functions.Any(function => function.Name == "at$whole"), Is.EqualTo(hasCopy));
  }

  /// <summary>#3987, test design 1 and 3: the method reads a field in capitals as an integer; Java code may write a coordinate, and any other field.</summary>
  [TestCase("WORDS", true)]
  [TestCase("DX", true)]
  [TestCase("X", false)]
  [TestCase("X1", false)]
  [TestCase("Words", false)]
  public void AFieldInCapitals_IsReadAsAnInteger(string name, bool isWhole) {
    var legalized = Same(Script($"const T = new Int32Array([3, 1, 4, 1, 5, 9, 2, 6, 5]); class Sized {{ constructor(k) {{ this.{name} = (k === 0 ? 16 : 24) / 4; }} "
      + $"sum() {{ let t = 0; for (let i = 0; i < this.{name}; ++i) t = (t * 31 + T[i]) | 0; return t; }} }} export function f(n) {{ n = n | 0; return new Sized(n & 1).sum(); }}"));
    var sum = legalized.Functions.Single(function => function.Name.Contains("sum", StringComparison.Ordinal));
    Assert.That(IrTree.Nodes(sum.Body).OfType<IrBinary>().Any(binary => binary.Left.Type == IrType.F64), Is.EqualTo(!isWhole));
  }

  /// <summary>#3987, test design 3: a private or read-only field of C# is the module's own; one that others may write, a property and a record are not.</summary>
  [TestCase("class", "private double words;", true)]
  [TestCase("class", "public readonly double words;", true)]
  [TestCase("class", "public double words;", false)]
  [TestCase("class", "internal double words;", false)]
  [TestCase("class", "public double words { get; set; }", false)]
  [TestCase("record", "private double words;", false)]
  public void AFieldOfCSharp_IsReadAsAnIntegerWhereOthersCannotWriteIt(string kind, string field, bool isWhole) {
    var imported = CSharpFrontend.Import("Copied.cs", $"public sealed {kind} Sized {{ {field} public Sized(int k) {{ this.words = k == 0 ? 4.0 : 6.0; }} public int Sum() {{ int t = 0; for (int i = 0; i < this.words; ++i) t = t * 31 + i; return t; }} }} "
      + "public static class Copied { public static int f(int n) { return new Sized(n & 1).Sum(); } }");
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    var legalized = Legalized(imported.Module!);
    foreach (var n in _arguments)
      Assert.That(FloatCountersTests.Called(legalized, "f", n), Is.EqualTo(FloatCountersTests.Called(imported.Module!, "f", n)), $"n = {n}");
    var sum = legalized.Functions.Single(function => function.Name.Contains("Sum", StringComparison.Ordinal));
    Assert.That(IrTree.Nodes(sum.Body).OfType<IrBinary>().Any(binary => binary.Left.Type == IrType.F64), Is.EqualTo(!isWhole));
  }

  /// <summary>Test design 5: a function of more nodes than the limit has no copy.</summary>
  [TestCase(0, true)]
  [TestCase(1, false)]
  public void TheLimit_IsOfNodes(int over, bool hasCopy) {
    var (n, x, t) = (L("n", IrType.I32), L("x", IrType.F64), L("t", IrType.I32));
    var counted = new IrReturn(new IrConvert(IrType.I32, R(x), IrConversion.Saturate));
    // Each statement has one node, a constant, and the last one two.
    IrStmt[] filling = [new IrDeclare(t, I(0)), .. Enumerable.Range(0, JvmWholeCopies.CopyLimit - 3 + over).Select(value => new IrAssign(t, I(value)))];
    var module = new IrModule("Copied", [Function("g", IrType.I32, [x], [.. filling, counted]), Function("f", IrType.I32, [n], new IrReturn(new IrCall("g", IrType.I32, [new IrConvert(IrType.F64, R(n))])))]);
    Assert.That(IrTree.Nodes(module.Functions[0].Body).Count(), Is.EqualTo(JvmWholeCopies.CopyLimit + over));
    Assert.That(Same(module).Functions.Any(function => function.Name == "g$whole"), Is.EqualTo(hasCopy));
  }

  /// <summary>Test design 3: O0030 switches the copies off, and a second legalization makes none.</summary>
  [Test]
  public void TheOptions_SwitchThemOff() {
    var module = Script("const T = new Int32Array([3, 1, 4]); " + Sum + "export function f(n) { n = n | 0; return sum(T, T.length - 1) + n; }");
    Assert.That(Signatures(Legalized(module, new TargetPassOptions { Disabled = new HashSet<string> { "O0030" } }), "sum"), Is.EqualTo("sum(f64)"));
    Assert.That(Signatures(Legalized(module, TargetPassOptions.None), "sum"), Is.EqualTo("sum(f64)"));
    var legalized = Legalized(module);
    Assert.That(Signatures(Legalized(legalized), "sum"), Is.EqualTo(Signatures(legalized, "sum")));
  }

  /// <summary>Test design 6: the verifier takes the classes of drawn modules, and java gives the values of the interpreter; java code still passes a double.</summary>
  [TestCase("jvm/8", Category = "Slow")]
  [TestCase("jvm/21", Category = "Slow")]
  public void Java_GivesTheSameValues(string profile) {
    var modules = Enumerable.Range(0, 12).Select(seed => new FloatCountersTests.Drawn(new Random(seed), calls: true).Module() with { Name = $"Drawn{seed}" }).ToList();
    var opened = modules.Select(module => module with { Functions = [.. module.Functions.Select(function => function with { IsPublic = true })] }).ToList();
    var calls = opened.SelectMany(module => FloatCountersTests.Arguments.Select(n => (module, n))).ToList();
    var files = opened.SelectMany(module => JvmEmitter.Emit(Legalized(module), JvmProfile.Parse(profile))).ToList();
    var printed = RunHarness(files, $$"""
      public class Harness {
        interface Body { Object run(); }
        static void print(Body body) {
          try { System.out.println(body.run()); } catch (RuntimeException thrown) { System.out.println("thrown"); }
        }
        public static void main(String[] args) {
          {{string.Concat(calls.Select(call => $"print(() -> {call.module.Name}.f({call.n}, {call.n} / 2.0));\n"))}}
          print(() -> Drawn0.g0(1, 0.5, 2.0) == Drawn0.g0(1, 0.5, 2.0));
        }
      }
      """).Split('\n');
    Assert.That(printed, Is.EqualTo(calls.Select(call => FloatCountersTests.Called(call.module, "f", call.n, call.n / 2.0) is var value && value.Contains(':') ? "thrown" : value).Append("true")));
  }

}
