using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Perl.PerlIr;

namespace Polypiler.Tests.Backends.Perl;

/// <summary>
/// The order of operands in Perl (#3021, #4147, #4496, #4549): perl puts a variable, an element and a field on its stack as an
/// alias, so an operand one behind it may write is copied first, and no other. The values are node's and .NET's, of the same source.
/// </summary>
[TestFixture]
public sealed class PerlOperandOrderTests {

  private const string Script = """
    let g = 1;
    const a = [1, 2];
    function swap() { a[0] = 5; return 2; }
    function change() { g = 9; return 2; }
    function add(x, y) { return x * 10 + y; }
    class P { constructor() { this.v = 1; } bump() { this.v = 7; return 2; } handed() { return add(this.v, this.bump()); } held() { const l = [this.v, this.bump()]; return l[0] * 10 + l[1]; } }
    export function elementHanded() { a[0] = 1; return add(a[0], swap()); }
    export function elementInList() { a[0] = 1; const l = [a[0], swap()]; return l[0] * 10 + l[1]; }
    export function elementAdded() { a[0] = 1; return a[0] + swap(); }
    export function globalHanded() { g = 1; return add(g, change()); }
    export function globalAdded() { g = 1; return g + change() + g; }
    export function arrayOfAClosure() { let c = [1, 2]; const s = () => { c = [5, 6]; return 1; }; return c[s()]; }
    export function closureHanded() { let c = 1; const s = () => { c = 9; return 2; }; return add(c, s()); }
    export function closureInList() { let c = 1; const s = () => { c = 9; return 2; }; const l = [c, s()]; return l[0] * 10 + l[1]; }
    export function textOfAClosure() { let t = "ab"; const s = () => { t = "xyz"; return 1; }; return (t + s()).length * 10 + t.length; }
    export function fieldHanded() { return new P().handed(); }
    export function fieldInList() { return new P().held(); }
    /** @param {int32} k */
    export function stepAdded(k) { return k + k++; }
    /** @param {int32} k */
    export function stepHanded(k) { return add(k, k++); }
    /** @param {int32} k */
    export function assignedAdded(k) { return k + (k = 5); }
    /** @param {int32} k */
    export function assignedHanded(k) { return add((k = 5), k++); }
    /** @param {int32} k */
    export function compared(k) { let r = 0; if (k < k++) r = 1; if (k > --k) r += 2; if (k === k++) r += 4; return r; }
    /** @param {int32} k */
    export function chosen(k) { return (k > 0 ? k : 3) + k++; }
    /** @param {int32} k */
    export function elementStepped(k) { const b = [1, 2, 3, 4]; return b[k] + ++b[k]; }
    /** @param {int32} k */
    export function greatest(k) { return Math.max(k, k = 0) * 10 + Math.min(k, k++); }
    """;

  private const string Source = """
    using System.Collections.Generic;
    public static class Order {
      private struct Pair { public int X; public int Y; }
      private interface IStep { int Next(); }
      private class Up : IStep { public int N; public virtual int Next() { N = N + 1; return N; } public int Sum() { return N * 10 + Next(); } }
      private sealed class Down : Up { public override int Next() { N = N - 3; return N; } }
      private static int _g;
      private static List<int> _l = new List<int>();
      private static int Two(int x, int y) { return x * 10 + y; }
      private static int Grow() { _l[0] = 7; _l.Add(1); return _l.Count; }
      private static int Step() { _g = _g + 1; return _g; }
      public static int Sum(int k) { return k + k++; }
      public static int Handed(int k) { return Two(k, ++k); }
      public static int ListElement(int k) { _l = new List<int>(); _l.Add(k); return Two(_l[0], Grow()); }
      public static int Virtual(int k) { Up u = new Down(); u.N = k; return u.Sum(); }
      public static int Interface(int k) { Up u = new Up(); u.N = k; IStep s = u; return Two(u.N, s.Next()); }
      public static int EntryKey(int k) { var d = new Dictionary<int, int>(); d[k++] = k; d[k] = k++; return d[1] * 10 + d[2] + k * 100; }
      public static int EntryByCalls(int k) { _g = k; var d = new Dictionary<int, int>(); d[Step()] = Step(); return d[k + 1]; }
      public static int StructElement(int k) { var p = new Pair[4]; p[k++].X = k; p[k].Y = Step() - _g + k++; return p[1].X * 100 + p[2].Y * 10 + k; }
      public static int StructVariable(int k) { Pair p = new Pair(); p.X = k; p.Y = Two(p.X, k++); p.X = p.Y + k; return p.X; }
      public static int StructOfAClosure(int k) { Pair p = new Pair(); p.X = k; System.Func<int> f = () => { p.X = 9; return 2; }; return Two(p.X, f()) * 10 + p.X; }
      public static int Nested(int k) { return Two(Two(k, k++), Two(k, k++)) + k; }
      private static int Fresh() { var b = new int[] { 3, 4, 5, 6, 7 }; return b[1]; }
      private static int Renew() { _l = new List<int>(); return Fresh(); }
      public static int ReplacedElement(int k) { var a = new int[] { k, 2 }; return a[0] + ((a = new int[] { 8, 9 })[1] + Fresh()); }
      public static int ReplacedRow(int k) { var a = new int[][] { new int[] { k } }; return a[0][0] + Row(a); }
      private static int Row(int[][] a) { a[0] = new int[] { 8, 9 }; return Fresh(); }
      public static int ReplacedList(int k) { _l = new List<int>(); _l.Add(k); return _l[0] + Renew(); }
      public static int ReplacedObject(int k) { var u = new Up(); u.N = k; return u.N + ((u = new Up()).N + Fresh()); }
      public static int EntryWalked(int k) { var d = new Dictionary<int, long>(); d[k++] = k; d[k] = k++; d[1] = k++; int s = k; foreach (var e in d) s = s * 100 + e.Key * 10 + (int)e.Value; return s; }
      public static long Wide(long k) { return k * 3 + (k = 4) + k; }
      public static double Real(double k) { return k - (k = 0.5) * k; }
    }
    """;

  private static readonly Lazy<IrModule> _module = new(() => PrototypeFixture.Import("Order.cs", Source));

  private static readonly Lazy<GeneratedCSharp> _compiled = new(() => GeneratedCSharp.CompileSource(Source));

  private static readonly string[] _functions = ["Sum", "Handed", "ListElement", "Virtual", "Interface", "EntryKey", "EntryByCalls", "StructElement", "StructVariable", "StructOfAClosure", "Nested",
    "ReplacedElement", "ReplacedRow", "ReplacedList", "ReplacedObject", "EntryWalked"];

  private static readonly PrototypeCall[] _calls = [.. _functions.Select(name => new PrototypeCall(name, [1])), new("Wide", [7L]), new("Real", [2.0])];

  /// <summary>What .NET gives, computed once: the functions share static fields, which the profiles' tests, run side by side, would write at the same time.</summary>
  private static readonly Lazy<string[]> _expected = new(() => [.. _calls.Select(call => $"{call}: {PrototypeFixture.InvokedOutcome(_compiled.Value.Method(call.Method), call)}")]);

  /// <summary>Test design, happy path and equivalence: every kind of operand, before every kind of write, in each profile.</summary>
  [TestCase("perl/5"), TestCase("perl/5.8"), TestCase("perl/5.6")]
  public void CSharpOperands_GiveWhatDotNetGives(string profile) {
    Assert.That(PerlReferenceTests.Outcomes(_module.Value, _calls, profile), Is.EqualTo(_expected.Value));
  }

  /// <summary>Test design, happy path: the operands of a script whose functions, closures and steps write them.</summary>
  [Test, Category("EndToEnd")]
  public void JavaScriptOperands_GiveWhatNodeGives() {
    var directory = Path.Combine(Path.GetTempPath(), "polypiler-operands-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try {
      File.WriteAllText(Path.Combine(directory, "m.mjs"), Script);
      var calls = Regex.Matches(Script, @"export function (\w+)\((\w*)\)").Select(match => (Name: match.Groups[1].Value, Argument: match.Groups[2].Length > 0 ? "1" : "")).ToList();
      File.WriteAllText(Path.Combine(directory, "oracle.mjs"), "import * as m from './m.mjs';\n" + string.Concat(calls.Select(call => $"console.log('{call.Name}', m.{call.Name}({call.Argument}));\n")));
      using var written = new StringWriter();
      Assert.That(Program.Run(["translate", Path.Combine(directory, "m.mjs"), "--from", "javascript", "--to", "perl", "--output", directory], written, written), Is.Zero, written.ToString());
      var file = Directory.EnumerateFiles(directory, "*.pm", SearchOption.AllDirectories).Single();
      var text = File.ReadAllText(file);
      var package = Regex.Match(text, @"^package ([\w:]+);", RegexOptions.Multiline).Groups[1].Value;
      var names = calls.Select(call => Regex.Match(text, $"^sub ({Regex.Replace(call.Name, "[A-Z]", match => "_?" + match.Value)})\\b", RegexOptions.Multiline | RegexOptions.IgnoreCase).Groups[1].Value);
      var script = $"require './{Path.GetRelativePath(directory, file).Replace('\\', '/')}';\n" + string.Concat(calls.Zip(names, (call, name) => $"print '{call.Name} ', 0 + {package}::{name}({call.Argument}), \"\\n\";\n"));
      Assert.That(Lines(Backends.Perl.PerlTool.Executable, directory, "-e", script), Is.EqualTo(Lines("node", directory, "oracle.mjs")), text);
    } finally {
      Directory.Delete(directory, true);
    }
  }

  /// <summary>Test design, boundary: an operand nothing behind it may write stays as it is.</summary>
  [TestCase("static int[] _a = { 1, 2 }; static int Peek(List<int> l) { return l[0] + _a[1]; } public static int F(List<int> l, int k) { return l[k] * 2 + Peek(l); }", TestName = "a call that reads a list and a table")]
  [TestCase("static int Fill(int n) { var b = new int[2]; b[0] = n; return b[0]; } static int Two(int x, int y) { return x - y; } public static int F(int[] a, int k) { return Two(a[k], Fill(k)); }", TestName = "a call that writes an array it made")]
  [TestCase("static int Set(byte[] b) { b[0] = 1; return 2; } static int Two(int x, int y) { return x - y; } public static int F(int[] a, byte[] b, int k) { return Two(a[k], Set(b)); }", TestName = "a call that writes elements of another type")]
  [TestCase("static readonly int[] _t = { 1, 2 }; static int Set(int[] a) { a[0] = 1; return 2; } static int Two(int x, int y) { return x - y; } public static int F(int[] a, int k) { return Two(_t[k], Set(a)); }", TestName = "an element of a constant table")]
  [TestCase("static int Two(int x, int y) { return x - y; } public static int F(int k) { return Two(k++, k); }", TestName = "the write comes first")]
  [TestCase("class C { public int N; public int Get(int x) { return N + x; } } static int Two(int x, int y) { return x - y; } public static int F(int[] a, int k) { var c = new C(); return Two(a[k], c.Get(1)); }", TestName = "a method that only reads")]
  public void AnOperandNothingWrites_IsNotCopied(string members) => Assert.That(Emitted(members), Does.Not.Contain("$_h"));

  /// <summary>Test design, boundary: a call of a function value may write what a closure writes, an element and a field, and no variable no closure writes.</summary>
  [Test]
  public void ACallOfAFunctionValue_WritesWhatAClosureMay() {
    Assert.Multiple(() => {
      Assert.That(Emitted("static int Two(int x, int y) { return x - y; } static int G(Func<int> f, int k) { return Two(k, f()); } public static int F(int k) { return G(() => 1, k); }"), Does.Not.Contain("$_h"));
      Assert.That(Emitted("static int Two(int x, int y) { return x - y; } static int G(Func<int> f, int[] a, int k) { return Two(a[k], f()); } public static int F(int[] a, int k) { return G(() => 1, a, k); }"), Does.Contain("(do { my $_h = ($k < @{$a_}"));
    });
  }

  /// <summary>Test design, boundary: the entry of a map is put in one assignment where the order of its key and its value does not count.</summary>
  [Test]
  public void AnEntry_IsPutInOneAssignmentWhereTheOrderDoesNotCount() {
    Assert.Multiple(() => {
      Assert.That(Emitted("public static void F(Dictionary<int, int> d, int k) { d[k] = k + 1; }"), Does.Match(@"\(\$d_?\)->\{\$k\} = "));
      Assert.That(Emitted("public static void F(Dictionary<int, int> d, int k) { d[k++] = k; }"), Does.Contain("my ($_m, $_k, $_v) = "));
      Assert.That(Emitted("static int Say(int n) { Console.WriteLine(\"said\"); return n; } public static void F(Dictionary<int, int> d, int k) { d[Say(k)] = Say(k + 1); }"), Does.Contain("my ($_m, $_k, $_v) = "));
    });
  }

  /// <summary>Test design, equivalence: what an optional variable holds, behind a default and where it was tested, is an alias too; the values are the interpreter's.</summary>
  [Test]
  public void AnOptionalALaterOperandWrites_IsCopied() {
    var (held, k) = (L("o", IrType.Optional(IrType.I32)), L("k", IrType.I32));
    var write = new IrUnwrap(new IrBind(held, new IrSome(I(5))));
    IrFunction Of(string name, IrExpr read) => Function(name, IrType.I32, [k], new IrDeclare(held, new IrSome(R(k))), new IrReturn(Bin(IrBinaryOp.Add, read, write)));
    var module = new IrModule("M", [Of("Chosen", new IrCoalesce(R(held), I(3))), Of("Tested", new IrUnwrap(R(held)) { IsTested = true })]);
    PrototypeCall[] calls = [new("Chosen", [1]), new("Tested", [1])];
    Assert.That(Emit(module), Does.Contain("(do { my $_h = $o })"));
    Assert.That(PerlReferenceTests.Outcomes(module, calls, "perl/5"), Is.EqualTo(calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(module, call)}")));
  }

  /// <summary>Test design, equivalence: the payload of a union goes with the pair that holds it, when a later operand replaces the variable; the values are the interpreter's.</summary>
  [TestCase(true), TestCase(false)]
  public void APayloadOfAUnionALaterOperandReplaces_IsCopied(bool isTested) {
    var type = IrType.Union(IrType.I32, IrType.String);
    var (held, k) = (L("u", type), L("k", IrType.I32));
    var replaced = new IrUnionValue(new IrBind(held, new IrUnionOf(type, 0, I(5))), 0);
    var function = Function("F", IrType.I32, [k], new IrDeclare(held, new IrUnionOf(type, 0, R(k))), new IrReturn(Bin(IrBinaryOp.Add, new IrUnionValue(R(held), 0) { IsTested = isTested }, replaced)));
    var module = new IrModule("M", [function]);
    PrototypeCall[] calls = [new("F", [1]), new("F", [40])];
    Assert.That(PerlReferenceTests.Outcomes(module, calls, "perl/5"), Is.EqualTo(calls.Select(call => $"{call}: {PrototypeFixture.InterpretedOutcome(module, call)}")));
  }

  /// <summary>Test design, error path: a function that walks a sequence, whose next element any code may make, may write everything.</summary>
  [Test]
  public void AFunctionThatMayWriteEverything_HasItsOperandsCopied() {
    var (element, sequence, numbers) = (L("e", IrType.I32), L("s", IrType.Sequence(IrType.I32, true)), L("a", IrType.Array(IrType.I32)));
    var walk = Function("Walk", false, IrType.I32, [sequence], new IrForEachSequence(element, R(sequence), Block()), new IrReturn(I(1)));
    var read = Function("F", IrType.I32, [numbers, sequence], new IrReturn(Bin(IrBinaryOp.Add, new IrArrayLoad(R(numbers), I(0)), new IrCall("Walk", IrType.I32, [R(sequence)]))));
    Assert.That(Emit(new IrModule("M", [walk, read])), Does.Contain("(do { my $_h = (0 < @{"));
  }

  private static string Emitted(string members)
    => Emit(PrototypeFixture.Import("Sample.cs", "using System;\nusing System.Collections.Generic;\npublic static class Sample { " + members + " }"));

  private static string[] Lines(string program, string directory, params string[] arguments) {
    var start = new ProcessStartInfo(program, arguments) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, program + ": " + error.Result + output);
    return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
  }

}
