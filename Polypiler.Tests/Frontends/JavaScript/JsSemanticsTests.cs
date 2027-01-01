using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Analysis.Dynamic;
using Polypiler.Core.Frontends.JavaScript.Semantics;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// JavaScript's semantics table and its helpers (#1639, ADR 0300 decision 4), checked against node:
/// every operator of the table on every pair of the sample values runs through the helpers in the
/// interpreter and must give what node gave on the same values, as the sealed recording
/// <c>tests/fixtures/javascript/semantics/golden/operators.golden</c> holds it - test262's way, the
/// outcome of each case written down. A function converted and a BigInt are refused with a
/// <c>TypeError</c> where node computes something, which the table's trap states. The typed expansions
/// compute what the helpers compute, and the table classifies every call of a helper.
/// </summary>
[TestFixture]
public sealed class JsSemanticsTests {

  private static readonly JsSemantics Table = JsSemantics.Instance;

  [Test]
  public void TheFrontend_AndTheCommand_NameTheTable() => Assert.That(Polypiler.Core.Frontends.JavaScript.JavaScriptFrontend.Semantics, Is.SameAs(Table));

  private static readonly string Fixture = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "javascript", "semantics");

  private static DynamicType E(IrType type, IrVariantTag? tag = null) => DynamicType.Exact(type, tag);

  private static IrConst I(int value) => new(IrType.I32, value);

  private static IrConst D(double value) => new(IrType.F64, BitConverter.DoubleToInt64Bits(value));

  private static IrExpr Of(IrVariantTag tag, IrExpr? payload) => new IrVariantOf(tag, payload);

  private static IrExpr Text(string value) => Of(IrVariantTag.String, new IrStrConst(value));

  private static IrExpr Number(double value) => Of(IrVariantTag.F64, D(value));

  private static IrExpr Array(params IrExpr[] elements) => Of(IrVariantTag.Sequence, new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.Variant), elements));

  /// <summary>A sample value: the label node's recording names it by, the IR that makes it and its element of the lattice.</summary>
  private sealed record Sample(string Label, IrExpr Value, DynamicType Element);

  /// <summary>The sample values, in the order of <c>record.mjs</c>: each kind of value, the edges of ToInt32 and ToUint32, and strings that StringToNumber reads and refuses.</summary>
  private static readonly Sample[] _samples = [
    new("undefined", Of(IrVariantTag.Undefined, null), DynamicType.Optional(DynamicType.Nothing, DynamicMissing.Undefined)),
    new("null", Of(IrVariantTag.Null, null), DynamicType.Optional(DynamicType.Nothing, DynamicMissing.Null)),
    new("true", Of(IrVariantTag.Bool, new IrConst(IrType.Bool, 1)), E(IrType.Bool, IrVariantTag.Bool)),
    new("false", Of(IrVariantTag.Bool, new IrConst(IrType.Bool, 0)), E(IrType.Bool, IrVariantTag.Bool)),
    new("0", Number(0), E(IrType.F64, IrVariantTag.F64)),
    new("-0", Number(-0.0), E(IrType.F64, IrVariantTag.F64)),
    new("1", Number(1), E(IrType.F64, IrVariantTag.F64)),
    new("-1.5", Number(-1.5), E(IrType.F64, IrVariantTag.F64)),
    new("2**31", Number(2147483648.0), E(IrType.F64, IrVariantTag.F64)),
    new("2**32+1", Number(4294967297.0), E(IrType.F64, IrVariantTag.F64)),
    new("NaN", Number(double.NaN), E(IrType.F64, IrVariantTag.F64)),
    new("Infinity", Number(double.PositiveInfinity), E(IrType.F64, IrVariantTag.F64)),
    new("-Infinity", Number(double.NegativeInfinity), E(IrType.F64, IrVariantTag.F64)),
    new("i32:7", Of(IrVariantTag.I32, I(7)), E(IrType.I32, IrVariantTag.I32)),
    new("''", Text(""), E(IrType.String, IrVariantTag.String)),
    new("'a'", Text("a"), E(IrType.String, IrVariantTag.String)),
    new("'b'", Text("b"), E(IrType.String, IrVariantTag.String)),
    new("' 12 '", Text(" 12 "), E(IrType.String, IrVariantTag.String)),
    new("'0x10'", Text("0x10"), E(IrType.String, IrVariantTag.String)),
    new("'1e3'", Text("1e3"), E(IrType.String, IrVariantTag.String)),
    new("'-0'", Text("-0"), E(IrType.String, IrVariantTag.String)),
    new("[]", Array(), E(IrType.Array(IrType.Variant), IrVariantTag.Sequence)),
    new("[1,2]", Array(Number(1), Number(2)), E(IrType.Array(IrType.Variant), IrVariantTag.Sequence)),
    new("[null]", Array(Of(IrVariantTag.Null, null)), E(IrType.Array(IrType.Variant), IrVariantTag.Sequence)),
    new("[[1,2],3]", Array(Array(Number(1), Number(2)), Number(3)), E(IrType.Array(IrType.Variant), IrVariantTag.Sequence)),
    new("{}", Of(IrVariantTag.Map, new IrCollection(IrCollectionOp.MapNew, IrVariants.PayloadType(IrVariantTag.Map)!, [])), E(IrVariants.PayloadType(IrVariantTag.Map)!, IrVariantTag.Map)),
    new("new Box", Of(IrVariantTag.Object, new IrNew(IrType.Object(UnionCases.Box), UnionCases.Box.Constructors[0], [])), E(IrVariants.RootObjectType, IrVariantTag.Object)),
    new("function", Of(IrVariantTag.Function, new IrFunctionRef(IrVariants.PayloadType(IrVariantTag.Function)!, "Fn")), E(IrVariants.PayloadType(IrVariantTag.Function)!, IrVariantTag.Function)),
    new("10n", Of(IrVariantTag.BigInt, new IrBigConst(new BigInteger(10))), E(IrType.BigInt, IrVariantTag.BigInt))
  ];

  /// <summary>An operator of the recording: the helper and its code that compute it, the type of the helper's result and the operation of the table.</summary>
  private sealed record Operator(string Name, string Helper, int? Code, IrType Type, DynamicOperation Operation, bool Binary);

  private static readonly Operator[] _operators = [
    new("+", JsHelpers.Add, null, IrType.Variant, DynamicOperation.Add, true),
    new("-", JsHelpers.Arithmetic, 0, IrType.F64, DynamicOperation.Subtract, true),
    new("*", JsHelpers.Arithmetic, 1, IrType.F64, DynamicOperation.Multiply, true),
    new("/", JsHelpers.Arithmetic, 2, IrType.F64, DynamicOperation.Divide, true),
    new("%", JsHelpers.Arithmetic, 3, IrType.F64, DynamicOperation.Modulo, true),
    new("**", JsHelpers.Arithmetic, 4, IrType.F64, DynamicOperation.Power, true),
    new("&", JsHelpers.Bits, 0, IrType.F64, DynamicOperation.And, true),
    new("|", JsHelpers.Bits, 1, IrType.F64, DynamicOperation.Or, true),
    new("^", JsHelpers.Bits, 2, IrType.F64, DynamicOperation.Xor, true),
    new("<<", JsHelpers.Bits, 3, IrType.F64, DynamicOperation.ShiftLeft, true),
    new(">>", JsHelpers.Bits, 4, IrType.F64, DynamicOperation.ShiftRight, true),
    new(">>>", JsHelpers.Bits, 5, IrType.F64, DynamicOperation.ShiftRightUnsigned, true),
    new("<", JsHelpers.Compare, 0, IrType.Bool, DynamicOperation.Less, true),
    new("<=", JsHelpers.Compare, 1, IrType.Bool, DynamicOperation.LessOrEqual, true),
    new(">", JsHelpers.Compare, 2, IrType.Bool, DynamicOperation.Greater, true),
    new(">=", JsHelpers.Compare, 3, IrType.Bool, DynamicOperation.GreaterOrEqual, true),
    new("==", JsHelpers.Equality, 0, IrType.Bool, DynamicOperation.Equal, true),
    new("!=", JsHelpers.Equality, 1, IrType.Bool, DynamicOperation.NotEqual, true),
    new("===", JsHelpers.Equality, 2, IrType.Bool, DynamicOperation.StrictEqual, true),
    new("!==", JsHelpers.Equality, 3, IrType.Bool, DynamicOperation.StrictNotEqual, true),
    new("neg", JsHelpers.Negate, null, IrType.F64, DynamicOperation.Negate, false),
    new("~", JsHelpers.BitNot, null, IrType.F64, DynamicOperation.Not, false),
    new("truthy", JsHelpers.Truthy, null, IrType.Bool, DynamicOperation.Truthiness, false),
    new("ToNumber", JsHelpers.ToNumber, null, IrType.F64, DynamicOperation.ToNumber, false),
    new("ToString", JsHelpers.ToString, null, IrType.String, DynamicOperation.ToString, false),
    new("typeof", JsHelpers.TypeOf, null, IrType.String, DynamicOperation.TypeOf, false)
  ];

  /// <summary>The module: every helper, the samples by their index, and a function per operator that applies its helper to two samples.</summary>
  private static readonly Lazy<IrModule> _module = new(() => {
    var which = new IrLocal("which", IrType.I32);
    var left = new IrLocal("i", IrType.I32);
    var right = new IrLocal("j", IrType.I32);
    var arguments = new IrLocal("arguments", IrType.Array(IrType.Variant));
    IrExpr SampleOf(IrLocal index) => new IrCall("Sample", IrType.Variant, [new IrLocalRef(index)]);
    var made = _samples.Select((sample, index) => (IrStmt)new IrIf(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(which), I(index)), new IrBlock([new IrReturn(sample.Value)]), null))
      .Append(new IrReturn(Of(IrVariantTag.Undefined, null)));
    var drivers = _operators.Select((op, index) => new IrFunction($"Op{index}", true, op.Type, op.Binary ? [left, right] : [left], [], new IrBlock([
      new IrReturn(new IrCall(op.Helper, op.Type, [.. op.Code is { } code ? [I(code)] : System.Array.Empty<IrExpr>(), SampleOf(left), .. op.Binary ? [SampleOf(right)] : System.Array.Empty<IrExpr>()]))
    ])));
    return new IrModule("JsSemantics", [
      UnionCases.BoxConstructor(),
      new IrFunction("Fn", false, IrType.Variant, [arguments], [], new IrBlock([new IrReturn(Number(1))])),
      new IrFunction("Sample", false, IrType.Variant, [which], [], new IrBlock([.. made])),
      .. JsHelpers.All.Values.OrderBy(function => function.Name, StringComparer.Ordinal),
      .. drivers
    ], JsHelpers.Constants(JsHelpers.All.Keys)) { Types = [UnionCases.Box] };
  });

  /// <summary>Node's recording: the outcome by operator and the labels of the operands.</summary>
  private static readonly Lazy<IReadOnlyDictionary<(string Op, string Left, string Right), string>> _recorded = new(() => File.ReadLines(Path.Combine(Fixture, "golden", "operators.golden"))
    .Where(line => line.Length > 0)
    .Select(line => line.Split('\t'))
    .ToDictionary(fields => (fields[0], fields[1], fields[2]), fields => fields[3]));

  /// <summary>An outcome as the comparison reads it: a Number by its bits, with every NaN one; a string by its code units.</summary>
  private static string Canonical(string outcome) {
    if (!outcome.StartsWith("n:", StringComparison.Ordinal))
      return outcome.StartsWith("s:", StringComparison.Ordinal) ? "s:" + JsonSerializer.Deserialize<string>(outcome[2..]) : outcome;
    var text = outcome[2..];
    var value = text == "-0" ? -0.0 : double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
    return Bits(value);
  }

  private static string Bits(double value) => double.IsNaN(value) ? "n:NaN" : "n:" + BitConverter.DoubleToInt64Bits(value).ToString("x16", CultureInfo.InvariantCulture);

  /// <summary>What the helper of an operator gives on two samples, in the canonical form of <see cref="Canonical"/>.</summary>
  private static string Outcome(Func<object?> run) => Outcome(run, out _);

  private static string Outcome(Func<object?> run, out object? value) {
    try {
      value = run();
    } catch (IrException exception) {
      value = null;
      return ReferenceEquals(exception.Class, IrExceptionClass.NullReferenceException) ? "E:TypeError" : "E:" + exception.Class.Name;
    }

    return value switch {
      double number => Bits(number),
      bool flag => "b:" + (flag ? "true" : "false"),
      string text => "s:" + text,
      IrVariant { Tag: IrVariantTag.F64, Value: double number } => Bits(number),
      IrVariant { Tag: IrVariantTag.String, Value: string text } => "s:" + text,
      IrVariant { Tag: IrVariantTag.BigInt, Value: BigInteger big } => "i:" + big.ToString(CultureInfo.InvariantCulture),
      _ => "unexpected " + value
    };
  }

  /// <summary>
  /// Whether two Numbers are at most one unit in the last place apart: ECMA-262 leaves
  /// <c>Number::exponentiate</c> implementation-approximated (§6.1.6.1.3), and V8's <c>pow</c> is not
  /// always the correctly rounded result that <c>PowEcma</c> gives - node writes 2**-46.5 one unit low.
  /// </summary>
  private static bool WithinAnUlp(string actual, string expected) {
    if (!actual.StartsWith("n:", StringComparison.Ordinal) || !expected.StartsWith("n:", StringComparison.Ordinal) || actual == "n:NaN" || expected == "n:NaN")
      return false;
    var (a, e) = (long.Parse(actual[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture), long.Parse(expected[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    return Math.Abs(a - e) <= 1;
  }

  /// <summary>Whether a sample has no element of the table where it is converted: a function or a BigInt.</summary>
  private static bool Refusable(Sample sample) => sample.Label is "function" or "10n";

  private static IEnumerable<TestCaseData> Operators() => _operators.Select(op => new TestCaseData(op.Name).SetName($"Operator_{Name(op.Name)}_IsWhatNodeComputes"));

  private static string Name(string op) => op switch {
    "+" => "Plus",
    "-" => "Minus",
    "*" => "Times",
    "/" => "Divide",
    "%" => "Remainder",
    "**" => "Power",
    "&" => "BitAnd",
    "|" => "BitOr",
    "^" => "BitXor",
    "<<" => "ShiftLeft",
    ">>" => "ShiftRight",
    ">>>" => "ShiftRightUnsigned",
    "<" => "Less",
    "<=" => "LessOrEqual",
    ">" => "Greater",
    ">=" => "GreaterOrEqual",
    "==" => "LooseEqual",
    "!=" => "LooseNotEqual",
    "===" => "StrictEqual",
    "!==" => "StrictNotEqual",
    "~" => "BitNot",
    _ => op
  };

  /// <summary>
  /// Every pair of samples gives what node gave, or - only where an operand is a function or a BigInt -
  /// the <c>TypeError</c> of the refusal; every failure is one the table's trap states, and every result
  /// is of the element the table's result says.
  /// </summary>
  [TestCaseSource(nameof(Operators))]
  public void EveryPair_IsWhatNodeComputes(string name) {
    var index = System.Array.FindIndex(_operators, op => op.Name == name);
    var op = _operators[index];
    var domain = new DynamicFacts(Table.Joins);
    var (agreed, refused) = (0, 0);
    for (var i = 0; i < _samples.Length; ++i)
      for (var j = 0; j < (op.Binary ? _samples.Length : 1); ++j) {
        var (a, b) = (_samples[i], op.Binary ? _samples[j] : null);
        var right = b?.Element ?? DynamicType.Nothing;
        var expected = Canonical(_recorded.Value[(op.Name, a.Label, b?.Label ?? "-")]);
        object[] arguments = op.Binary ? [i, j] : [i];
        var actual = Outcome(() => IrInterpreter.Call(_module.Value, $"Op{index}", arguments), out var result);
        var what = $"{a.Label} {op.Name} {b?.Label}";
        if (actual.StartsWith("E:", StringComparison.Ordinal))
          Assert.That(Table.Trap(op.Operation, a.Element, right), Is.EqualTo(JsSemantics.TypeError), $"{what} fails, which the table must state");
        if (actual == expected || (op.Operation == DynamicOperation.Power && WithinAnUlp(actual, expected))) {
          ++agreed;
          if (result is not null)
            Assert.That(domain.Contains(DynamicFact.Proven(Table.Result(op.Operation, a.Element, right)), result), Is.True, $"{what} = {result}, the table says {Table.Result(op.Operation, a.Element, right)}");

          continue;
        }

        Assert.That(actual, Is.EqualTo("E:TypeError"), $"{what}: node gives {expected}");
        Assert.That(Refusable(a) || (b is not null && Refusable(b)), Is.True, $"{what} is refused, but node gives {expected}");
        ++refused;
      }

    Assert.That(agreed, Is.GreaterThan(refused * 4), "most pairs are computed as node does");
  }

  [Test]
  public void TheRecording_HasEveryCase_AndNoOther() {
    var cases = _operators.SelectMany(op => _samples.SelectMany(a => op.Binary ? _samples.Select(b => (op.Name, a.Label, b.Label)) : [(op.Name, a.Label, "-")])).ToHashSet();
    Assert.That(_recorded.Value.Keys.ToHashSet().SetEquals(cases), Is.True, "the samples and operators of record.mjs are this test's");
  }

  [Test]
  public void TheHelpers_PassTheVerifier_AndCallOnlyHelpers() {
    Assert.That(IrVerifier.Verify(_module.Value), Is.Empty);
    foreach (var helper in JsHelpers.All.Values) {
      Assert.That(helper.Name, Does.StartWith(JsHelpers.Prefix));
      Assert.That(IrTree.Nodes(helper.Body).OfType<IrCall>().Select(call => call.Function), Has.All.Matches<string>(JsHelpers.IsHelper), helper.Name);
    }
  }

  [Test]
  public void Closure_TakesEveryHelperCalled_AndIgnoresOtherNames() {
    Assert.That(JsHelpers.Closure([JsHelpers.Add]).Select(function => function.Name),
      Is.EqualTo(new[] { JsHelpers.Add, JsHelpers.BigText, JsHelpers.ObjectText, JsHelpers.ToNumber, JsHelpers.ToPrimitive, JsHelpers.ToString }.Order(StringComparer.Ordinal)));
    Assert.That(JsHelpers.Closure([JsHelpers.TypeOf]).Select(function => function.Name), Is.EqualTo(new[] { JsHelpers.TypeOf }));
    Assert.That(JsHelpers.Closure(["Main", "PlyVarArith"]), Is.Empty);
    Assert.That(JsHelpers.Closure([JsHelpers.Equality, JsHelpers.Equality]).Select(function => function.Name), Does.Contain(JsHelpers.LooseEqual).And.Contain(JsHelpers.StrictEqual));
    Assert.That(() => JsHelpers.Closure(null!), Throws.ArgumentNullException);
    Assert.That(() => JsHelpers.IsHelper(null!), Throws.ArgumentNullException);
  }

  /// <summary>The integer edges of ToInt32 and ToUint32 (§7.1.6, §7.1.7) through the helpers: on, just inside and just outside each.</summary>
  [TestCase(2147483647.0, 0, "&", 0.0)]
  [TestCase(2147483647.0, -1, "&", 2147483647.0)]
  [TestCase(2147483648.0, -1, "&", -2147483648.0)]
  [TestCase(4294967295.0, -1, "&", -1.0)]
  [TestCase(4294967296.0, -1, "&", 0.0)]
  [TestCase(-2147483649.0, -1, "&", 2147483647.0)]
  [TestCase(-1.0, 0, ">>>", 4294967295.0)]
  [TestCase(-1.0, 32, ">>>", 4294967295.0)]
  [TestCase(-1.0, 33, ">>>", 2147483647.0)]
  [TestCase(1.0, 31, "<<", -2147483648.0)]
  [TestCase(1.0, 32, "<<", 1.0)]
  [TestCase(-8.0, 1, ">>", -4.0)]
  [TestCase(1e21, 0, "|", -559939584.0)]
  [TestCase(-0.9, -1, "&", 0.0)]
  public void ToInt32AndToUint32_WrapAtTheirEdges(double left, int right, string op, double expected) {
    var code = System.Array.IndexOf(["&", "|", "^", "<<", ">>", ">>>"], op);
    var a = new IrLocal("a", IrType.F64);
    var b = new IrLocal("b", IrType.I32);
    var call = new IrCall(JsHelpers.Bits, IrType.F64, [I(code), Of(IrVariantTag.F64, new IrLocalRef(a)), Of(IrVariantTag.I32, new IrLocalRef(b))]);
    var module = new IrModule("Edges", [.. JsHelpers.Closure([JsHelpers.Bits]), new IrFunction("F", true, IrType.F64, [a, b], [], new IrBlock([new IrReturn(call)]))]);
    Assert.That(IrInterpreter.Call(module, "F", [left, right]), Is.EqualTo(expected));
    var operation = op switch { "&" => DynamicOperation.And, "|" => DynamicOperation.Or, "<<" => DynamicOperation.ShiftLeft, ">>" => DynamicOperation.ShiftRight, _ => DynamicOperation.ShiftRightUnsigned };
    var expanded = Table.Expand(operation, new IrLocalRef(a), E(IrType.F64), new IrLocalRef(b), E(IrType.I32))!;
    var typed = module with { Functions = [.. module.Functions, new IrFunction("G", true, IrType.F64, [a, b], [], new IrBlock([new IrReturn(expanded)]))] };
    Assert.That(IrVerifier.Verify(typed), Is.Empty);
    Assert.That(IrInterpreter.Call(typed, "G", [left, right]), Is.EqualTo(expected), "the expansion");
  }

  /// <summary>The kinds of operand the typed expansions cover, with values of each that the recording's samples hold.</summary>
  private static readonly Dictionary<string, (IrType Type, object[] Values)> _kinds = new() {
    ["f64"] = (IrType.F64, [0.0, -0.0, 1.0, -1.5, 2147483648.0, 4294967297.0, double.NaN, double.PositiveInfinity, double.NegativeInfinity]),
    ["i32"] = (IrType.I32, [7, 0, -1, int.MinValue, int.MaxValue]),
    ["str"] = (IrType.String, ["", "a", "b", " 12 ", "0x10", "1e3", "-0"]),
    ["bool"] = (IrType.Bool, [true, false])
  };

  private static IEnumerable<TestCaseData> Expansions() {
    foreach (var op in _operators)
      foreach (var left in _kinds.Keys)
        foreach (var right in op.Binary ? [.. _kinds.Keys] : new[] { "-" })
          yield return new TestCaseData(op.Name, left, right).SetName($"Expand_{Name(op.Name)}_{left}_{right}");
  }

  /// <summary>Typed operands given in variants: the table's expansion on the typed values computes what the helper computes, wherever the table has one.</summary>
  [TestCaseSource(nameof(Expansions))]
  public void Expansion_ComputesWhatTheHelperComputes(string name, string leftKind, string rightKind) {
    var op = _operators.Single(candidate => candidate.Name == name);
    var (leftType, leftValues) = _kinds[leftKind];
    var a = new IrLocal("a", leftType);
    var leftElement = E(leftType);
    IrLocal? b = op.Binary ? new IrLocal("b", _kinds[rightKind].Type) : null;
    var rightElement = b is null ? DynamicType.Nothing : E(b.Type);
    var expanded = Table.Expand(op.Operation, new IrLocalRef(a), leftElement, b is null ? null : new IrLocalRef(b), rightElement);
    if (expanded is null) {
      Assert.That(Expected(op.Operation, leftKind, rightKind), Is.False, "the table has an expansion of this pair");
      return;
    }

    Assert.That(expanded.Type, Is.EqualTo(Table.Result(op.Operation, leftElement, rightElement).ToIrType()));
    IrExpr Box(IrLocal local) => Of(IrVariants.TagOf(local.Type)!.Value, new IrLocalRef(local));
    IrLocal[] parameters = b is null ? [a] : [a, b];
    var helper = new IrCall(op.Helper, op.Type, [.. op.Code is { } code ? [I(code)] : System.Array.Empty<IrExpr>(), .. parameters.Select(Box)]);
    var module = new IrModule("Expansion", [
      .. JsHelpers.Closure([op.Helper]),
      new IrFunction("H", true, op.Type, parameters, [], new IrBlock([new IrReturn(helper)])),
      new IrFunction("E", true, expanded.Type, parameters, [], new IrBlock([new IrReturn(expanded)]))
    ]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var rightValues = b is null ? new object?[] { null } : _kinds[rightKind].Values;
    foreach (var x in leftValues)
      foreach (var y in rightValues) {
        object[] arguments = y is null ? [x] : [x, y];
        Assert.That(Outcome(() => IrInterpreter.Call(module, "E", arguments)), Is.EqualTo(Outcome(() => IrInterpreter.Call(module, "H", arguments))), $"{x} {name} {y}");
      }
  }

  /// <summary>Whether the table should expand an operation on two exact kinds: every operation on Numbers, the string and comparing ones on strings, conversions and equality of each.</summary>
  private static bool Expected(DynamicOperation operation, string left, string right) {
    var numbers = left is "f64" or "i32" && right is "f64" or "i32" or "-";
    var strings = left == "str" && right is "str" or "-";
    return operation switch {
      DynamicOperation.Add => numbers || left == "str" || right == "str",
      DynamicOperation.Less or DynamicOperation.LessOrEqual or DynamicOperation.Greater or DynamicOperation.GreaterOrEqual => numbers || strings,
      DynamicOperation.StrictEqual or DynamicOperation.StrictNotEqual => true,
      DynamicOperation.Equal or DynamicOperation.NotEqual => left == right || (left is "f64" or "i32" && right is "f64" or "i32") || (left != "bool" && right != "bool"),
      DynamicOperation.Truthiness or DynamicOperation.ToNumber or DynamicOperation.ToString or DynamicOperation.TypeOf => true,
      _ => numbers
    };
  }

  [Test]
  public void Result_FollowsTheKindsOfTheOperands() {
    var number = E(IrType.F64);
    var text = E(IrType.String);
    var array = E(IrType.Array(IrType.Variant), IrVariantTag.Sequence);
    var function = E(IrVariants.PayloadType(IrVariantTag.Function)!, IrVariantTag.Function);
    var undefined = DynamicType.Optional(DynamicType.Nothing, DynamicMissing.Undefined);
    Assert.That(Table.Result(DynamicOperation.Add, number, E(IrType.I32)), Is.EqualTo(number), "two Numbers");
    Assert.That(Table.Result(DynamicOperation.Add, E(IrType.Bool), undefined), Is.EqualTo(number), "no string and no object");
    Assert.That(Table.Result(DynamicOperation.Add, number, text), Is.EqualTo(text), "a string on the right");
    Assert.That(Table.Result(DynamicOperation.Add, array, number), Is.EqualTo(text), "an array on the left, whose primitive is its text");
    Assert.That(Table.Result(DynamicOperation.Add, DynamicType.Variant, number), Is.EqualTo(DynamicType.Variant), "anything, which may be a BigInt");
    Assert.That(Table.Result(DynamicOperation.Add, E(IrType.BigInt), E(IrType.BigInt)), Is.EqualTo(DynamicType.Variant), "two BigInts, whose sum has no element of the table");
    Assert.That(Table.Result(DynamicOperation.Add, function, number).ToString(), Is.EqualTo(DynamicType.Union(Table.Joins, number, text).ToString()), "a function");
    Assert.That(Table.Result(DynamicOperation.Add, DynamicType.Optional(text, DynamicMissing.Null), number).ToString(), Is.EqualTo(DynamicType.Union(Table.Joins, number, text).ToString()), "a string or null");
    Assert.That(Table.Result(DynamicOperation.Add, DynamicType.Nominal(UnionCases.Box), number), Is.EqualTo(text), "an instance");
    Assert.That(Table.Result(DynamicOperation.ShiftRightUnsigned, text, text), Is.EqualTo(number));
    Assert.That(Table.Result(DynamicOperation.StrictNotEqual, text, number), Is.EqualTo(E(IrType.Bool)));
    Assert.That(Table.Result(DynamicOperation.TypeOf, DynamicType.Variant, DynamicType.Nothing), Is.EqualTo(text));
    Assert.That(Table.Result(DynamicOperation.Index, array, number), Is.EqualTo(DynamicType.Variant), "what the table does not state");
    Assert.That(Table.Result(DynamicOperation.Add, DynamicType.Union(Table.Joins, number, E(IrType.Bool)), number), Is.EqualTo(number), "a union of primitives");
    Assert.That(Table.Result(DynamicOperation.Add, DynamicType.Optional(DynamicType.Nothing, DynamicMissing.Empty), number), Is.EqualTo(DynamicType.Variant), "Empty, no value of JavaScript's, so any, a BigInt among them");
    Assert.That(Table.Language, Is.EqualTo("javascript"));
    Assert.That(Table.Joins.Join(IrType.I32, IrType.F32), Is.EqualTo(IrType.F64), "one Number");
    Assert.That(Table.Joins.Join(IrType.I32, IrType.String), Is.Null);
    Assert.That(Table.Joins.Join(IrType.Enum(new IrEnumType("C", IrType.I32, [new("A", 0)])), IrType.I32), Is.Null, "an enum");
    Assert.That(() => Table.Result(DynamicOperation.Add, null!, number), Throws.ArgumentNullException);
    Assert.That(() => Table.Result(DynamicOperation.Add, number, null!), Throws.ArgumentNullException);
  }

  [Test]
  public void Trap_IsATypeError_WhereAFunctionOrABigIntIsConvertedToANumber() {
    var number = E(IrType.F64);
    var function = E(IrVariants.PayloadType(IrVariantTag.Function)!, IrVariantTag.Function);
    var big = E(IrType.BigInt);
    Assert.That(Table.Trap(DynamicOperation.Add, number, number), Is.EqualTo(DynamicTrap.None));
    Assert.That(Table.Trap(DynamicOperation.Add, number, function), Is.EqualTo(JsSemantics.TypeError));
    Assert.That(Table.Trap(DynamicOperation.Multiply, big, number), Is.EqualTo(JsSemantics.TypeError), "a BigInt beside a Number");
    Assert.That(Table.Trap(DynamicOperation.Less, big, number), Is.EqualTo(DynamicTrap.None), "a BigInt is ordered against a Number");
    Assert.That(Table.Trap(DynamicOperation.Equal, DynamicType.Variant, number), Is.EqualTo(JsSemantics.TypeError), "anything may be a function");
    Assert.That(Table.Trap(DynamicOperation.StrictEqual, function, big), Is.EqualTo(DynamicTrap.None), "=== converts nothing");
    Assert.That(Table.Trap(DynamicOperation.TypeOf, big, DynamicType.Nothing), Is.EqualTo(DynamicTrap.None));
    Assert.That(Table.Trap(DynamicOperation.Truthiness, function, DynamicType.Nothing), Is.EqualTo(DynamicTrap.None), "a function is true");
    Assert.That(Table.Trap(DynamicOperation.Truthiness, big, DynamicType.Nothing), Is.EqualTo(DynamicTrap.None), "a BigInt is true unless 0n");
    Assert.That(Table.Trap(DynamicOperation.Call, function, DynamicType.Nothing), Is.EqualTo(JsSemantics.TypeError), "what the table does not state");
    Assert.That(JsSemantics.TypeError.MayFail, Is.True);
    Assert.That(() => Table.Trap(DynamicOperation.Add, null!, number), Throws.ArgumentNullException);
    Assert.That(() => Table.Trap(DynamicOperation.Add, number, null!), Throws.ArgumentNullException);
  }

  [Test]
  public void Expand_RefusesWhatIsNotExact_AndChecksItsArguments() {
    var x = new IrLocalRef(new IrLocal("x", IrType.F64));
    var v = new IrLocalRef(new IrLocal("v", IrType.Variant));
    var array = E(IrType.Array(IrType.Variant), IrVariantTag.Sequence);
    Assert.That(Table.Expand(DynamicOperation.Add, v, DynamicType.Variant, x, E(IrType.F64)), Is.Null);
    Assert.That(Table.Expand(DynamicOperation.Add, v, array, x, E(IrType.F64)), Is.Null, "an array's text is the helper's");
    Assert.That(Table.Expand(DynamicOperation.Add, x, E(IrType.F64, IrVariantTag.Date), x, E(IrType.F64)), Is.Null, "a tag of no Number");
    Assert.That(Table.Expand(DynamicOperation.Equal, v, array, v, array), Is.Null, "objects by identity: the helper");
    Assert.That(Table.Expand(DynamicOperation.StrictEqual, v, array, x, E(IrType.F64)), Is.Null, "an object and a primitive: the helper");
    Assert.That(Table.Expand(DynamicOperation.TypeOf, v, DynamicType.Variant, null, DynamicType.Nothing), Is.Null);
    Assert.That(Table.Expand(DynamicOperation.TypeOf, v, DynamicType.Union(Table.Joins, E(IrType.F64), E(IrType.String)), null, DynamicType.Nothing), Is.Null);
    Assert.That(Table.Expand(DynamicOperation.TypeOf, v, array, null, DynamicType.Nothing), Is.EqualTo(new IrStrConst("object")));
    Assert.That(Table.Expand(DynamicOperation.TypeOf, v, E(IrVariants.PayloadType(IrVariantTag.Function)!, IrVariantTag.Function), null, DynamicType.Nothing), Is.EqualTo(new IrStrConst("function")));
    Assert.That(Table.Expand(DynamicOperation.TypeOf, v, E(IrType.BigInt, IrVariantTag.BigInt), null, DynamicType.Nothing), Is.EqualTo(new IrStrConst("bigint")));
    Assert.That(Table.Expand(DynamicOperation.Index, x, E(IrType.F64), x, E(IrType.F64)), Is.Null);
    Assert.That(() => Table.Expand(DynamicOperation.Add, null!, E(IrType.F64), x, E(IrType.F64)), Throws.ArgumentNullException);
    Assert.That(() => Table.Expand(DynamicOperation.Add, x, null!, x, E(IrType.F64)), Throws.ArgumentNullException);
    Assert.That(() => Table.Expand(DynamicOperation.Add, x, E(IrType.F64), x, null!), Throws.ArgumentNullException);
  }

  private static IEnumerable<TestCaseData> Calls() {
    var a = new IrLocalRef(new IrLocal("a", IrType.Variant));
    var b = new IrLocalRef(new IrLocal("b", IrType.Variant));
    foreach (var op in _operators) {
      IrExpr[] arguments = [.. op.Code is { } code ? [I(code)] : System.Array.Empty<IrExpr>(), a, .. op.Binary ? [b] : System.Array.Empty<IrExpr>()];
      yield return new TestCaseData(new IrCall(op.Helper, op.Type, arguments), op.Operation, op.Binary).SetName($"Classify_{Name(op.Name)}");
    }

    yield return new TestCaseData(new IrCall(JsHelpers.LooseEqual, IrType.Bool, [a, b]), DynamicOperation.Equal, true).SetName("Classify_LooseEqualHelper");
    yield return new TestCaseData(new IrCall(JsHelpers.StrictEqual, IrType.Bool, [a, b]), DynamicOperation.StrictEqual, true).SetName("Classify_StrictEqualHelper");
  }

  [TestCaseSource(nameof(Calls))]
  public void Classify_RecognisesEveryHelperCall(IrExpr call, DynamicOperation operation, bool binary) {
    var recognised = Table.Classify(call);
    Assert.That(recognised, Is.Not.Null);
    Assert.That(recognised!.Operation, Is.EqualTo(operation));
    Assert.That(recognised.Right is not null, Is.EqualTo(binary));
  }

  [Test]
  public void Classify_PassesOverEverythingElse() {
    var a = new IrLocalRef(new IrLocal("a", IrType.Variant));
    Assert.That(Table.Classify(I(1)), Is.Null);
    Assert.That(Table.Classify(new IrCall(JsHelpers.Arithmetic, IrType.F64, [I(5), a, a])), Is.Null, "no such code");
    Assert.That(Table.Classify(new IrCall(JsHelpers.Bits, IrType.F64, [I(6), a, a])), Is.Null);
    Assert.That(Table.Classify(new IrCall(JsHelpers.Compare, IrType.Bool, [I(-1), a, a])), Is.Null);
    Assert.That(Table.Classify(new IrCall(JsHelpers.Equality, IrType.Bool, [I(4), a, a])), Is.Null);
    Assert.That(Table.Classify(new IrCall(JsHelpers.Arithmetic, IrType.F64, [new IrLocalRef(new IrLocal("k", IrType.I32)), a, a])), Is.Null, "a code that is no constant");
    Assert.That(Table.Classify(new IrCall(JsHelpers.ToPrimitive, IrType.Variant, [a])), Is.Null, "an inner helper");
    Assert.That(Table.Classify(new IrCall("Other", IrType.Variant, [a])), Is.Null);
    Assert.That(() => Table.Classify(null!), Throws.ArgumentNullException);
  }

  [Test]
  public void Names_AreJavaScriptsTypes_AndHelpersItsPlyJsFunctions() {
    Assert.That(Table.Name((DynamicExact)E(IrType.I32)), Is.EqualTo("Number"));
    Assert.That(Table.Name((DynamicExact)E(IrType.F32)), Is.EqualTo("Number"));
    Assert.That(Table.Name((DynamicExact)E(IrType.String)), Is.EqualTo("String"));
    Assert.That(Table.Name((DynamicExact)E(IrType.Bool)), Is.EqualTo("Boolean"));
    Assert.That(Table.Name((DynamicExact)E(IrType.BigInt)), Is.EqualTo("BigInt"));
    Assert.That(Table.Name((DynamicExact)E(IrType.Array(IrType.Variant), IrVariantTag.Sequence)), Is.EqualTo("Object"));
    Assert.That(Table.Name((DynamicExact)E(IrVariants.PayloadType(IrVariantTag.Function)!, IrVariantTag.Function)), Is.EqualTo("Function"));
    Assert.That(Table.Name((DynamicExact)E(IrType.Array(IrType.I32))), Is.EqualTo(IrType.Array(IrType.I32).ToString()), "a type JavaScript has no kind of");
    Assert.That(Table.IsHelper(JsHelpers.Add) && Table.IsHelper(JsHelpers.ObjectText), Is.True);
    Assert.That(Table.IsHelper("PlyJs") || Table.IsHelper("PlyVarArith") || Table.IsHelper("Add"), Is.False);
    Assert.That(() => Table.Name(null!), Throws.ArgumentNullException);
  }

  /// <summary>
  /// Node, run again on the recorder, still writes the sealed recording - a power within an ulp of it,
  /// as the <c>pow</c> of another V8 may round otherwise.
  /// </summary>
  [Test, Category("EndToEnd")]
  public void TheRecording_IsWhatNodeComputes() {
    var start = new ProcessStartInfo("node", [Path.Combine(Fixture, "record.mjs")]) { RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEnd();
    var error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, error);
    var actual = output.ReplaceLineEndings("\n").Split('\n');
    var expected = File.ReadAllText(Path.Combine(Fixture, "golden", "operators.golden")).ReplaceLineEndings("\n").Split('\n');
    Assert.That(actual, Has.Length.EqualTo(expected.Length));
    Assert.That(actual.Zip(expected).Where(line => !Agrees(line.First, line.Second)).Select(line => $"{line.First} / {line.Second}"), Is.Empty);
  }

  /// <summary>Whether a line node writes now agrees with the recorded one: the same, or a power within an ulp of it.</summary>
  private static bool Agrees(string actual, string expected) {
    if (actual == expected)
      return true;
    var (a, e) = (actual.Split('\t'), expected.Split('\t'));
    return a.Length == 4 && e.Length == 4 && a[0] == "**" && a[..3].SequenceEqual(e[..3]) && WithinAnUlp(Canonical(a[3]), Canonical(e[3]));
  }

}
