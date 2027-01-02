using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Perl.PerlIr;

namespace Polypiler.Tests.Backends.Perl;

/// <summary>
/// Arrays and strings that are null in Perl (#4391, #4339): null is no empty text, and a read of a null array or string is a
/// null reference, where perl makes an empty array of <c>undef</c> or takes its length for <c>undef</c>. The structs a method
/// gives are copied in a form perl reads (#3092, #4721). The values are .NET's and node's, of the same source.
/// </summary>
[TestFixture]
public sealed class PerlNullTests {

  private const string Source = """
    using System;
    using System.Collections.Generic;
    using System.Linq;
    public static class Nulls {
      private readonly record struct Pair(int Left, int Right);
      private readonly record struct Named(string Name, int N);
      private sealed record Titled(string Name, int N);
      private interface ISource { Pair Next(int value); }
      private sealed class Doubler : ISource { public Pair Next(int value) => new(value, value * 2); }
      private sealed class Finder { public Pair Find(int n) => new(n, 1); }
      private sealed class Holder { public string Text; public int[] Data; public Holder Other = null; public int Size() { return Data.Length; } public void Drop(int n) { Clear(ref Data, n); } }
      private static int _calls;
      private static string Maybe(int n) { _calls++; return n == 0 ? null : n == 1 ? "" : "ab"; }
      private static int[] Pick(int n) { return n == 0 ? null : n == 1 ? new int[0] : new[] { 4, 5, 6 }; }
      private static bool Same(string a, string b) { return a == b; }
      private static int Total(int[] a) { var s = 1; foreach (var x in a) s += x; return s; }
      private static int Weighted(int[] a) { var s = 1; for (var i = 0; i < a.Length; i++) s += a[i] * i; return s; }
      private static int Kind(Func<int> read) { try { return read(); } catch (NullReferenceException) { return -1; } catch (IndexOutOfRangeException) { return -2; } catch (Exception) { return -3; } }

      public static int Empty(int n) { return (Maybe(n) == "" ? 1 : 0) + ("" == Maybe(n) ? 2 : 0) + (Maybe(n) != "" ? 4 : 0) + (Maybe(n) == null ? 8 : 0); }
      public static int Word(int n) { var s = Maybe(n); return (s == "ab" ? 1 : 0) + (s == "" ? 2 : 0) + (s != "ab" ? 4 : 0); }
      public static int Both(int n) { var r = 0; for (var k = 0; k < 3; k++) r = r * 2 + (Same(Maybe(n), Maybe(k)) ? 1 : 0); return r; }
      public static int Once(int n) { _calls = 0; var same = Maybe(n) == Maybe(0); return _calls * 2 + (same ? 1 : 0); }
      public static int Struct(int n) { var r = 0; for (var k = 0; k < 3; k++) r = r * 2 + (new Named(Maybe(n), 1) == new Named(Maybe(k), 1) ? 1 : 0); return r; }
      public static int Record(int n) { var r = 0; for (var k = 0; k < 3; k++) r = r * 2 + (new Titled(Maybe(n), 1) == new Titled(Maybe(k), 1) ? 1 : 0); return r; }
      public static int Chosen(int n) { var s = n > 1 ? Maybe(n) : n == 1 ? "x" : null; return (s == "" ? 1 : 0) + (s == "x" ? 2 : 0) + (s ?? "") .Length * 4; }
      public static int Field(int n) { var h = new Holder(); if (n > 0) h.Text = Maybe(n); return (h.Text == "" ? 1 : 0) + Kind(() => h.Text.Length) * 2; }

      public static int TextLength(int n) { return Kind(() => Maybe(n).Length); }
      public static int TextUnit(int n) { return Kind(() => Maybe(n)[0]); }
      public static int TextPart(int n) { return Kind(() => Maybe(n).Substring(1).Length); }
      public static int TextFound(int n) { return Kind(() => Maybe(n).IndexOf("b", StringComparison.Ordinal)); }
      public static int Length(int n) { return Kind(() => Pick(n).Length); }
      public static int First(int n) { return Kind(() => Pick(n)[0]); }
      public static int Local(int n) { var a = Pick(n); var i = n; return Kind(() => a[i]) * 10 + (a == null ? 1 : 0); }
      public static int Before(int n) { var a = Pick(n); var i = n - 3; return Kind(() => a[i]); }
      public static int Stored(int n) { var a = Pick(n); return Kind(() => { a[1] = 7; return a[1]; }) * 10 + (a == null ? 1 : 0); }
      public static int Stepped(int n) { var a = Pick(n); return Kind(() => a[1]++ + ++a[1]); }
      public static int Walked(int n) { return Kind(() => Total(Pick(n))); }
      public static int Counted(int n) { return Kind(() => Weighted(Pick(n))); }
      public static int Member(int n) { var h = new Holder(); if (n > 0) h.Data = Pick(n); return Kind(() => h.Size()) * 100 + Kind(() => h.Data[0]) * 10 + Kind(() => h.Other.Size()); }

      public static int OfAMethod(int n) { var f = new Finder(); var hit = f.Find(n); return hit.Left * 10 + hit.Right; }
      private static void Give(out int[] data, int n) { data = Pick(n); }
      private static void Clear(ref int[] data, int n) { if (n == 0) data = null; }
      private static int SizeOf(ref int[] data) { return data.Length; }

      public static int ByOut(int n) { Give(out var data, n); return Kind(() => data.Length); }
      public static int ByRef(int n) { int[] data = { 9 }; Clear(ref data, n); var r = Kind(() => Weighted(data)); try { return r * 10 + SizeOf(ref data); } catch (NullReferenceException) { return r * 10 - 1; } }
      public static int ByRefElement(int n) { var rows = new[] { new[] { 1, 2 }, new[] { 3 } }; Clear(ref rows[0], n); return Kind(() => Total(rows[0])) * 10 + Kind(() => rows[1].Length); }
      public static int ByRefField(int n) { var h = new Holder { Data = new[] { 1, 2 } }; h.Drop(n); return Kind(() => h.Size()) * 10 + Kind(() => Weighted(h.Data)); }
      private static IEnumerable<int[]> Rows(int n) { yield return new[] { 2 }; yield return Pick(n); }
      public static int Yielded(int n) { var r = 1; try { foreach (var row in Rows(n)) for (var i = 0; i < row.Length; i++) r += row[i] * i; } catch (NullReferenceException) { return -r; } return r; }
      public static int Mapped(int n) { return Kind(() => { var r = 0; foreach (var size in Rows(n).Select(row => { var s = 1; for (var i = 0; i < row.Length; i++) s += row[i] * i; return s; })) r = r * 10 + size; return r; }); }
      public static int OfASlot(int n) { ISource source = new Doubler(); var pair = source.Next(n); var again = pair; return pair.Left + again.Right; }
    }
    """;

  private const string Script = """
    /** @param {int32} n @returns {int32[]|null} */
    function pick(n) { return n > 0 ? [1, 2] : null; }
    /** @param {int32} n @returns {string|null} */
    function text(n) { return n > 0 ? "xy" : null; }
    /** @param {int32} n */
    export function size(n) { try { return pick(n).length; } catch (e) { return e instanceof TypeError ? -1 : -2; } }
    /** @param {int32} n */
    export function first(n) { try { return pick(n)[0]; } catch (e) { return e instanceof TypeError ? -1 : -2; } }
    /** @param {int32} n */
    export function chars(n) { try { return text(n).length; } catch (e) { return e instanceof TypeError ? -1 : -2; } }
    """;

  private static readonly Lazy<IrModule> _module = new(() => PrototypeFixture.Import("Nulls.cs", Source));

  /// <summary>What .NET gives for every function and 0 to 3, computed once: the source has static fields, which two profiles' tests may not write side by side.</summary>
  private static readonly Lazy<string[]> _expected = new(() => {
    var compiled = GeneratedCSharp.CompileSource(Source);
    return [.. Calls().Select(call => $"{call.Method}({call.Arguments[0]}): {PrototypeFixture.InvokedOutcome(compiled.Method(call.Method), call)}")];
  });

  private static IEnumerable<PrototypeCall> Calls()
    => Regex.Matches(Source, @"public static int (\w+)\(int n\)").SelectMany(match => Enumerable.Range(0, 4).Select(n => new PrototypeCall(match.Groups[1].Value, [n])));

  /// <summary>Happy path, equivalence, boundary and error path: null, the empty and a filled value in every read, in each profile and object model, as .NET has it.</summary>
  [TestCase("perl/5", PerlObjectModel.Blessed), TestCase("perl/5.8", PerlObjectModel.Blessed), TestCase("perl/5.6", PerlObjectModel.Blessed), TestCase("perl/5", PerlObjectModel.InsideOut)]
  public void NullArraysAndStrings_AreWhatDotNetMakesOfThem(string profile, PerlObjectModel model) {
    var names = PerlEmitter.FunctionNames(_module.Value);
    var output = Run(_module.Value, string.Concat(Calls().Select(call => $$"""
      { my $r = eval { Nulls::{{names[call.Method]}}({{call.Arguments[0]}}) }; my $e = $@ =~ /^(\w+): / ? "trap $1" : $@; print "{{call.Method}}({{call.Arguments[0]}}): ", $e || $r, "\n"; }

      """)), PerlProfile.Parse(profile) with { ObjectModel = model });
    Assert.That(output.TrimEnd('\n').Split('\n'), Is.EqualTo(_expected.Value));
  }

  /// <summary>Byte strings as the storage of an array of bytes: the same null references.</summary>
  [Test]
  public void NullByteStrings_AreNullReferences() {
    var module = PrototypeFixture.Import("Bytes.cs", """
      public static class Bytes {
        private static byte[]? Pick(int n) { return n == 0 ? null : new byte[] { 7, 8 }; }
        public static int First(int n) { var a = Pick(n); var i = 1; try { return a[i]; } catch (System.NullReferenceException) { return -1; } }
        public static int Stored(int n) { var a = Pick(n); try { a[1] = 9; return a[1] + a.Length; } catch (System.NullReferenceException) { return -1; } }
        public static int Sum(int n) { var a = Pick(n); try { var s = 0; foreach (var b in a) s += b; return s; } catch (System.NullReferenceException) { return -1; } }
      }
      """);
    var output = Run(module, "print join(',', map { (Bytes::first($_), Bytes::stored($_), Bytes::sum($_)) } 0, 1), \"\\n\";",
      PerlProfile.Default with { ByteStorage = PerlByteStorage.String });
    Assert.That(output, Is.EqualTo("-1,-1,-1,8,11,15\n"));
  }

  /// <summary>A null array and a null string under <c>try</c> are node's TypeError: -1, -1, -1 for 0 and 2, 1, 2 for 1.</summary>
  [Test]
  public void NullInJavaScript_IsATypeError() {
    var imported = JavaScriptFrontend.Import("nulls.mjs", Script);
    Assert.That(imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty);
    Assert.That(Run(imported.Module!, "print join(',', map { (Nulls::size($_), Nulls::first($_), Nulls::chars($_)) } 0, 1), \"\\n\";", PerlProfile.Default), Is.EqualTo("-1,-1,-1,2,1,2\n"));
  }

  /// <summary>A module in which no null arises keeps the short forms: <c>eq</c>, <c>length</c> and a checked element.</summary>
  [Test]
  public void WithoutNull_TheFormsStayShort() {
    var source = Legalized(PrototypeFixture.Import("Plain.cs", """
      public static class Plain {
        public static bool Same(string a, string b) { return a == b; }
        public static bool Blank(string a) { return a == ""; }
        public static int Size(string a) { return a.Length; }
        public static int Total(int[] a) { var s = 0; for (var i = 0; i < a.Length; i++) s += a[i] * i; return s; }
        public static int At(int[] a, int i) { return a[i]; }
      }
      """));
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("(($a_ eq $b_) ? 1 : 0)"));
      Assert.That(source, Does.Contain("(($a_ eq \"\") ? 1 : 0)"));
      Assert.That(source, Does.Contain("length($a_)"));
      Assert.That(source, Does.Contain("($i < @{$a_} && $i >= 0 ? $a_->[$i] : die \"IndexOutOfRange: index $i\\n\")"));
      Assert.That(source, Does.Not.Contain("NullReference"));
    });
  }

  /// <summary>A choice that gives a string only where it is not null needs no second test; one that gives another string does.</summary>
  [Test]
  public void AStringFoundNotNull_IsNotTestedAgain() {
    var (n, a, b) = (L("n", IrType.I32), L("a", IrType.String), L("b", IrType.String));
    IrExpr maybe() => new IrConditional(Bin(IrBinaryOp.Equal, R(n), I(0)), new IrNull(IrType.String), new IrStrConst("ab"));
    IrFunction size(string name, IrExpr tested, IrExpr found) => Function(name, IrType.I32, [n],
      new IrDeclare(a, maybe()), new IrDeclare(b, maybe()),
      new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [new IrConditional(new IrIsNull(tested), new IrStrConst("null"), found)])));
    var source = Legalized(new IrModule("Found", [size("same", R(a), R(a)), size("held", new IrBind(b, R(a)), R(b)), size("other", R(a), R(b))], []));
    Assert.That(Regex.Count(source, "NullReference"), Is.EqualTo(1), source);
  }

  /// <summary>A field and a value the module tests for null are compared as such, by both spellings of the test.</summary>
  [Test]
  public void ATestedField_IsComparedAsOneThatMayBeNull() {
    var (a, b, held) = (L("a", IrType.String), L("b", IrType.String), L("held", IrType.String));
    static IrExpr equal(IrExpr left, IrExpr right) => new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [left, right]);
    var note = new IrClassType("Note");
    var text = new IrField("Text", IrType.String, false);
    note.Define([text]);
    var constructor = new IrConstructor("Note__ctor");
    note.DefineMembers([constructor], [], [], []);
    var given = L("note", IrType.Object(note));
    var source = Legalized(new IrModule("Tested", [
      Function("Note__ctor", false, IrType.Void, [given, a], new IrFieldStore(R(given), text, R(a)), new IrReturn(null)),
      Function("field", IrType.Bool, [given, b], new IrReturn(new IrConditional(new IrIsNull(new IrFieldLoad(R(given), text)), B(false), equal(new IrFieldLoad(R(given), text), R(b))))),
      Function("value", IrType.Bool, [a, b], new IrDeclare(held, null), new IrReturn(new IrConditional(new IrReferenceEquals(new IrNull(IrType.String), new IrBind(held, R(a))), B(false), equal(R(b), R(held))))),
      Function("swapped", IrType.Bool, [a, b], new IrReturn(new IrConditional(new IrReferenceEquals(R(b), new IrNull(IrType.String)), B(false), equal(R(a), R(b)))))
    ], []) { Types = [note] });
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain(", $b_); (defined($_l) && $_l eq $_r) ? 1 : 0 }"));
      Assert.That(source, Does.Contain("(defined($held) && $b_ eq $held ? 1 : 0)"));
      Assert.That(source, Does.Contain("(defined($b_) && $a_ eq $b_ ? 1 : 0)"));
    });
  }

  /// <summary>A string the module tests for null is compared as one that may be null; its members need no test of their own.</summary>
  [Test]
  public void ATestedString_IsComparedAsOneThatMayBeNull() {
    var a = L("a", IrType.String);
    var b = L("b", IrType.String);
    var source = Legalized(new IrModule("Tested", [
      Function("same", IrType.Bool, [a, b], new IrIf(new IrIsNull(R(a)), Block(new IrExprStmt(new IrCall("size", IrType.I32, [R(b)]))), null),
        new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [R(a), R(b)]))),
      Function("size", IrType.I32, [a], new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [R(a)])))
    ], []));
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("(defined($a_) && $a_ eq $b_ ? 1 : 0)"));
      Assert.That(source, Does.Contain("length($a_)"));
    });
  }

  private static readonly IrType _numbers = IrType.Array(IrType.I32);

  /// <summary>A private <c>pick(n)</c>, null for 0 and the numbers 4, 5 else, with functions that read what it gives.</summary>
  private static IrModule Picking(Func<IrExpr, IrExpr, IrFunction[]> readers, params IrGlobal[] globals) {
    var n = L("n", IrType.I32);
    var pick = Function("pick", false, _numbers, [n], new IrReturn(new IrConditional(Bin(IrBinaryOp.Equal, R(n), I(0)), new IrNull(_numbers), Numbers(4, 5))));
    return new IrModule("Picking", [pick, .. readers(new IrCall("pick", _numbers, [R(n)]), R(n))], []) { Globals = globals };
  }

  private static IrIntrinsic Numbers(params int[] values) => new(IrIntrinsicOp.ArrayOf, _numbers, [.. values.Select(value => I(value))]);

  private static IrStmt[] Sum(IrExpr array, bool byElement) {
    var (values, sum, at, value) = (L("values", _numbers), L("sum", IrType.I32), L("at", IrType.I32), L("value", IrType.I32));
    IrExpr read = new IrArrayLoad(R(values), R(at));
    return [
      new IrDeclare(values, array), new IrDeclare(sum, I(0)), new IrDeclare(at, I(0)),
      new IrFor(Bin(IrBinaryOp.Less, R(at), new IrArrayLength(R(values))),
        byElement ? Block(new IrDeclare(value, read), new IrAssign(sum, Bin(IrBinaryOp.Add, R(sum), R(value)))) : Block(new IrAssign(sum, Bin(IrBinaryOp.Add, R(sum), Bin(IrBinaryOp.Multiply, read, R(at))))),
        Block(new IrAssign(at, Bin(IrBinaryOp.Add, R(at), I(1))))),
      new IrReturn(R(sum))
    ];
  }

  private static string Outcomes(IrModule module, PerlProfile profile) => Run(module, """
    no strict 'refs';
    for my $name (sort @Picking::EXPORT_OK) {
      print "$name: ", join(', ', map { my $n = $_; my $r = eval { &{\&{"Picking::$name"}}($n) }; defined $r ? $r : $@ =~ /^(\w+):/ ? $1 : $@ =~ /undefined value as an ARRAY/ ? 'NullReference' : "died $@" } 0, 1), "\n";
    }
    """, profile);

  /// <summary>The two counted forms of a loop over an array: a null one is a null reference, not an empty array.</summary>
  [TestCase("perl/5"), TestCase("perl/5.6")]
  public void ALoopOverANullArray_IsANullReference(string profile) {
    var n = L("n", IrType.I32);
    var module = Picking((pick, _) => [
      Function("counted", IrType.I32, [n], Sum(pick, false)),
      Function("walked", IrType.I32, [n], Sum(pick, true))
    ]);
    Assert.That(Outcomes(module, PerlProfile.Parse(profile)), Is.EqualTo("counted: NullReference, 5\nwalked: NullReference, 9\n"));
  }

  /// <summary>A null array filled, cleared or copied is the null reference the IR says.</summary>
  [Test]
  public void AWholeNullArray_IsANullReference() {
    var (n, held) = (L("n", IrType.I32), L("held", _numbers));
    var length = new IrReturn(new IrArrayLoad(R(held), I(1)));
    IrStmt run(IrIntrinsicOp op, params IrExpr[] arguments) => new IrExprStmt(new IrIntrinsic(op, IrType.Void, arguments));
    var module = Picking((pick, _) => [
      Function("filled", IrType.I32, [n], new IrDeclare(held, pick), run(IrIntrinsicOp.ArrayFill, R(held), I(3)), length),
      Function("cleared", IrType.I32, [n], new IrDeclare(held, pick), run(IrIntrinsicOp.ArrayClear, R(held)), length),
      Function("copied", IrType.I32, [n], new IrDeclare(held, Numbers(1, 2)), run(IrIntrinsicOp.ArrayCopy, pick, I(0), R(held), I(0), I(2)), length)
    ]);
    Assert.That(Outcomes(module, PerlProfile.Default), Is.EqualTo("cleared: NullReference, 0\ncopied: NullReference, 5\nfilled: NullReference, 3\n"));
  }

  /// <summary>Equivalence classes of the ways a null takes to the loop, which would count to nothing where one is missed.</summary>
  [Test]
  public void ANull_IsFollowedOnEveryWay() {
    var n = L("n", IrType.I32);
    var given = L("given", _numbers);
    var (rows, list) = (L("rows", IrType.Array(_numbers)), L("list", IrType.List(_numbers)));
    var (held, each) = (L("held", _numbers), L("each", _numbers));
    var function = IrType.Function(_numbers, IrType.I32);
    var taker = IrType.Function(IrType.I32, _numbers);
    var global = new IrGlobal("shared", _numbers, new IrNull(_numbers));
    var late = new IrGlobal("late", _numbers, Numbers(1));
    IrStmt[] total(IrExpr array) => Sum(array, false);
    var module = Picking((pick, number) => [
      Function("argument", IrType.I32, [n], new IrReturn(new IrCall("total", IrType.I32, [pick]))),
      Function("total", false, IrType.I32, [given], total(R(given))),
      Function("assigned", IrType.I32, [n], [new IrDeclare(held, Numbers(1)), new IrAssign(held, pick), .. total(R(held))]),
      Function("bound", IrType.I32, [n], [new IrDeclare(held, null), .. total(new IrBind(held, pick))]),
      Function("global", IrType.I32, [n], [new IrIf(Bin(IrBinaryOp.NotEqual, number, I(0)), Block(new IrGlobalAssign(global, Numbers(4, 5))), null), .. total(new IrGlobalRef(global))]),
      Function("globalGiven", IrType.I32, [n], [new IrGlobalAssign(late, pick), .. total(new IrGlobalRef(late))]),
      Function("row", IrType.I32, [n], [new IrDeclare(rows, new IrNewArray(rows.Type, I(2))), new IrStore(R(rows), I(1), Numbers(4, 5)), .. total(new IrArrayLoad(R(rows), number))]),
      Function("literal", IrType.I32, [n], [new IrDeclare(rows, new IrIntrinsic(IrIntrinsicOp.ArrayOf, rows.Type, [pick])), .. total(new IrArrayLoad(R(rows), I(0)))]),
      Function("stored", IrType.I32, [n], [new IrDeclare(rows, new IrIntrinsic(IrIntrinsicOp.ArrayOf, rows.Type, [Numbers(1)])), new IrStore(R(rows), I(0), pick), .. total(new IrArrayLoad(R(rows), I(0)))]),
      Function("fallback", IrType.I32, [n], total(new IrCoalesce(new IrNone(IrType.Optional(_numbers)), pick))),
      Function("listed", IrType.I32, [n], [new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, list.Type, [])), new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(list), pick])), .. total(new IrCollection(IrCollectionOp.ListGet, _numbers, [R(list), I(0)]))]),
      Function("eachOf", IrType.I32, [n], [new IrDeclare(list, new IrCollection(IrCollectionOp.ListOf, list.Type, [pick])), new IrDeclare(held, Numbers(1)),
        new IrForEachCollection(R(list), EnumerationMode.Checked, each, null, Block(new IrAssign(held, R(each)))), .. total(R(held))]),
      Function("lambda", IrType.I32, [n], total(new IrInvoke(_numbers, new IrLambda(function, [], [n], [], Block(new IrReturn(pick))), [number]))),
      Function("reference", IrType.I32, [n], total(new IrInvoke(_numbers, new IrFunctionRef(function, "pick"), [number]))),
      Function("taken", IrType.I32, [n], new IrReturn(new IrInvoke(IrType.I32, new IrFunctionRef(taker, "takes"), [pick]))),
      Function("takes", false, IrType.I32, [given], total(R(given)))
    ], global, late);
    Assert.That(Outcomes(module, PerlProfile.Default), Is.EqualTo(string.Concat(
      new[] { "argument", "assigned", "bound", "each_of", "fallback", "global", "global_given", "lambda", "listed", "literal", "reference", "row", "stored", "taken" }.Select(name => $"{name}: NullReference, 5\n"))));
  }

  /// <summary>Equivalence classes of the ways through types: the fields of structs and classes, methods chosen by the object and function values.</summary>
  [Test]
  public void ANull_IsFollowedThroughTypes() {
    var n = L("n", IrType.I32);
    var given = L("given", _numbers);
    var made = new IrField("Made", _numbers, false);
    var single = new IrStructType("Single");
    single.Define([made]);

    var (source, maker) = (new IrInterfaceType("ISource"), new IrClassType("Maker"));
    var signature = new IrMethod("Next", "ISource__next", false) { Dispatch = IrDispatch.Abstract };
    source.DefineMembers([signature], [], []);
    maker.Inherit(null, [source]);
    var late = new IrField("Late", _numbers, false);
    maker.Define([late]);
    var constructor = new IrConstructor("Maker__ctor");
    var next = new IrMethod("Next", "Maker__next", false) { Dispatch = IrDispatch.Virtual, Implements = [signature] };
    var total = new IrMethod("Total", "Maker__total", false) { Dispatch = IrDispatch.Virtual };
    var fixedOne = new IrMethod("Give", "Maker__give", false);
    maker.DefineMembers([constructor], [next, total, fixedOne], [], []);
    var (self, selfSource) = (L("self", IrType.Object(maker)), L("self", IrType.Object(source)));
    var (i, m) = (L("i", IrType.Object(source)), L("m", IrType.Object(maker)));
    var function = IrType.Function(_numbers, IrType.I32);
    IrExpr create() => new IrNew(IrType.Object(maker), constructor, []);
    IrExpr isGiven(IrExpr number) => Bin(IrBinaryOp.NotEqual, number, I(0));

    var module = Picking((pick, number) => [
      Function("ISource__next", false, _numbers, [selfSource, n]),
      Function("Maker__ctor", false, IrType.Void, [self], new IrReturn(null)),
      Function("Maker__next", false, _numbers, [self, n], new IrReturn(pick)),
      Function("Maker__give", false, _numbers, [self, n], new IrReturn(pick)),
      Function("Maker__total", false, IrType.I32, [self, given], Sum(R(given), false)),
      Function("made", IrType.I32, [n], Sum(new IrFieldLoad(new IrStructNew(IrType.Struct(single), [pick]), made), false)),
      Function("slot", IrType.I32, [n], [new IrDeclare(i, create()), .. Sum(new IrMethodCall(_numbers, signature, R(i), [number]) { Kind = IrMethodCallKind.Interface }, false)]),
      Function("method", IrType.I32, [n], [new IrDeclare(m, create()), .. Sum(new IrMethodCall(_numbers, fixedOne, R(m), [number]), false)]),
      Function("passed", IrType.I32, [n], new IrDeclare(m, create()), new IrReturn(new IrMethodCall(IrType.I32, total, R(m), [pick]) { Kind = IrMethodCallKind.Virtual })),
      Function("field", IrType.I32, [n], [new IrDeclare(m, create()), new IrIf(isGiven(number), Block(new IrFieldStore(R(m), late, Numbers(4, 5))), null), .. Sum(new IrFieldLoad(R(m), late), false)]),
      Function("boundMethod", IrType.I32, [n], [new IrDeclare(m, create()), .. Sum(new IrInvoke(_numbers, new IrBoundMethod(function, R(m), next) { Kind = IrMethodCallKind.Virtual }, [number]), false)]),
      Function("inLambda", IrType.I32, [n], new IrReturn(new IrInvoke(IrType.I32, new IrLambda(IrType.Function(IrType.I32, _numbers), [], [given], LocalsOf(Sum(R(given), false)), Block(Sum(R(given), false))), [pick])))
    ]) with { Types = [single, source, maker] };
    Assert.That(Outcomes(module, PerlProfile.Default), Is.EqualTo(string.Concat(
      new[] { "bound_method", "field", "in_lambda", "made", "method", "passed", "slot" }.Select(name => $"{name}: NullReference, 5\n"))));
  }

  /// <summary>A null a generator yields, directly and through a function value, is no empty text where the loop reads it.</summary>
  [Test]
  public void AYieldedNull_IsFollowed() {
    var (n, each, sum, number) = (L("n", IrType.I32), L("each", IrType.String), L("sum", IrType.I32), L("number", IrType.I32));
    var (words, text) = (IrType.Sequence(IrType.String, true), IrType.Function(IrType.String, IrType.I32));
    IrFunction read(string name, string generator) => Function(name, IrType.I32, [n], new IrDeclare(sum, I(5)),
      new IrForEachSequence(each, new IrCall(generator, words, [R(n)]), Block(new IrIf(new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [R(each), new IrStrConst("")]), Block(new IrAssign(sum, I(7))), null))),
      new IrReturn(R(sum)));
    var module = new IrModule("Picking", [
      Function("word", false, IrType.String, [number], new IrReturn(new IrConditional(Bin(IrBinaryOp.Equal, R(number), I(0)), new IrNull(IrType.String), new IrStrConst("")))),
      Function("words", false, words, [n], new IrYield(new IrCall("word", IrType.String, [R(n)]))),
      Function("made", false, words, [n], new IrYield(new IrInvoke(IrType.String, new IrFunctionRef(text, "word"), [R(n)]))),
      read("direct", "words"), read("through", "made")
    ], []);
    Assert.That(Outcomes(module, PerlProfile.Default), Is.EqualTo("direct: 5, 7\nthrough: 5, 7\n"));
  }

  /// <summary>A null in the payload of a union and of a variant: null is no empty text, and its length is a null reference.</summary>
  [Test]
  public void ANullPayload_IsFollowed() {
    var (n, held, kept) = (L("n", IrType.I32), L("held", IrType.Union(IrType.I32, IrType.String)), L("kept", IrType.Variant));
    IrExpr text() => new IrConditional(Bin(IrBinaryOp.Equal, R(n), I(0)), new IrNull(IrType.String), new IrStrConst(""));
    IrExpr payload() => new IrUnionValue(R(held), 1);
    IrExpr variant() => new IrVariantValue(R(kept), IrVariantTag.String);
    IrFunction same(string name, IrStmt made, IrExpr read) => Function(name, IrType.Bool, [n], made, new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [read, new IrStrConst("")])));
    IrFunction size(string name, IrStmt made, IrExpr read) => Function(name, IrType.I32, [n], made, new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [read])));
    IrStmt union() => new IrDeclare(held, new IrUnionOf(held.Type, 1, text()));
    IrStmt boxed() => new IrDeclare(kept, new IrVariantOf(IrVariantTag.String, text()));
    var module = new IrModule("Picking", [same("same", union(), payload()), size("size", union(), payload()), same("vsame", boxed(), variant()), size("vsize", boxed(), variant())], []);
    Assert.That(Outcomes(module, PerlProfile.Default), Is.EqualTo("same: 0, 1\nsize: NullReference, 0\nvsame: 0, 1\nvsize: NullReference, 0\n"));
  }

  private static IrLocal[] LocalsOf(IEnumerable<IrStmt> statements) => [.. statements.OfType<IrDeclare>().Select(declare => declare.Local)];

  /// <summary>What a script prints that loads the module; a warning or a failure of it fails the test.</summary>
  private static string Run(IrModule module, string script, PerlProfile profile) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var lowered = PerlEmitter.Legalize(module, () => PrecomputedImplementations.Module, profile, FloatMode.Accurate);
    Assert.That(Problems(lowered, profile), Is.Empty);
    var file = PerlEmitter.Emit(lowered, profile)[0];
    var directory = Directory.CreateTempSubdirectory("polypiler-perl-null-").FullName;
    try {
      var path = Path.Combine(directory, file.Path);
      Directory.CreateDirectory(Path.GetDirectoryName(path)!);
      File.WriteAllText(path, file.Content);
      File.WriteAllText(Path.Combine(directory, "run.pl"), $"use strict; use warnings;\nrequire './{file.Path}';\n{script}\n");
      var start = new ProcessStartInfo(PerlTool.Executable) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
      start.ArgumentList.Add("run.pl");
      using var process = Process.Start(start)!;
      var error = process.StandardError.ReadToEndAsync();
      var output = process.StandardOutput.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
      process.WaitForExit();
      Assert.That((process.ExitCode, error.Result), Is.EqualTo((0, "")), file.Content);
      return output;
    } finally {
      Directory.Delete(directory, true);
    }
  }

}
