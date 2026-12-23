using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Analysis.Dynamic;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.Frontends.Perl.Semantics;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// Perl's semantics table and its helpers (#1595, ADR 0300 decision 4), checked against perl: every
/// operator of the table on every pair of the sample scalars runs through the helpers in the
/// interpreter and must give what perl 5.42 gave on the same values - the text and, for a number,
/// whether it is an IV or an NV - as the sealed recording
/// <c>tests/fixtures/perl/semantics/golden/operators.golden</c> holds it. A UV, which the variant does
/// not hold, is refused where perl computes one, which the table's trap states. The typed expansions
/// compute what the helpers compute, and the table classifies every call of a helper.
/// </summary>
[TestFixture]
public sealed class PerlSemanticsTests {

  private static readonly PerlSemantics Table = PerlSemantics.Instance;

  [Test]
  public void TheFrontend_NamesTheTable() => Assert.That(PerlFrontend.Semantics, Is.SameAs(Table));

  private static readonly string Fixture = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "perl", "semantics");

  private static DynamicType E(IrType type, IrVariantTag? tag = null) => DynamicType.Exact(type, tag);

  private static IrConst I(int value) => new(IrType.I32, value);

  private static IrExpr Of(IrVariantTag tag, IrExpr? payload) => new IrVariantOf(tag, payload);

  private static IrExpr Iv(long value) => Of(IrVariantTag.I64, new IrConst(IrType.I64, value));

  private static IrExpr Nv(double value) => Of(IrVariantTag.F64, new IrConst(IrType.F64, BitConverter.DoubleToInt64Bits(value)));

  private static IrExpr Pv(string value) => Of(IrVariantTag.String, new IrStrConst(value));

  private static readonly DynamicType _iv = E(IrType.I64, IrVariantTag.I64);
  private static readonly DynamicType _nv = E(IrType.F64, IrVariantTag.F64);
  private static readonly DynamicType _pv = E(IrType.String, IrVariantTag.String);

  /// <summary>A sample value: the label perl's recording names it by, the IR that makes it and its element of the lattice.</summary>
  private sealed record Sample(string Label, IrExpr Value, DynamicType Element);

  private static Sample Text(string label, string value) => new(label, Pv(value), _pv);

  /// <summary>The scalar samples, in the order of <c>record.pl</c>: each kind of scalar, the edges of the IVs and of the NVs that are integers, and strings that perl's numification reads and refuses.</summary>
  private static readonly Sample[] _scalars = [
    new("undef", Of(IrVariantTag.Undefined, null), DynamicType.Optional(DynamicType.Nothing, DynamicMissing.Undefined)),
    new("yes", Of(IrVariantTag.Bool, new IrConst(IrType.Bool, 1)), E(IrType.Bool, IrVariantTag.Bool)),
    new("no", Of(IrVariantTag.Bool, new IrConst(IrType.Bool, 0)), E(IrType.Bool, IrVariantTag.Bool)),
    new("0", Iv(0), _iv),
    new("1", Iv(1), _iv),
    new("-1", Iv(-1), _iv),
    new("7", Of(IrVariantTag.I32, I(7)), E(IrType.I32, IrVariantTag.I32)),
    new("IV_MAX", Iv(long.MaxValue), _iv),
    new("IV_MIN", Iv(long.MinValue), _iv),
    new("3037000500", Iv(3037000500), _iv),
    new("0.0", Nv(0.0), _nv),
    new("-0.0", Nv(-0.0), _nv),
    new("1.5", Nv(1.5), _nv),
    new("-1.5", Nv(-1.5), _nv),
    new("0.1", Nv(0.1), _nv),
    new("3.0", Nv(3.0), _nv),
    new("2**53", Nv(9007199254740992.0), _nv),
    new("2**53-1", Nv(9007199254740991.0), _nv),
    new("9.5e18", Nv(9.5e18), _nv),
    new("1e20", Nv(1e20), _nv),
    new("1e300", Nv(1e300), _nv),
    new("Inf", Nv(double.PositiveInfinity), _nv),
    new("-Inf", Nv(double.NegativeInfinity), _nv),
    new("NaN", Nv(double.NaN), _nv),
    Text("''", ""),
    Text("'0'", "0"),
    Text("'0.0'", "0.0"),
    Text("'00'", "00"),
    Text("'0E0'", "0E0"),
    Text("'-0'", "-0"),
    Text("'a'", "a"),
    Text("'b'", "b"),
    Text("'abc'", "abc"),
    Text("'-abc'", "-abc"),
    Text("'+abc'", "+abc"),
    Text("'3abc'", "3abc"),
    Text("' 12 '", " 12 "),
    Text("'\\n12'", "\n12"),
    Text("'0x10'", "0x10"),
    Text("'1e3'", "1e3"),
    Text("'1e'", "1e"),
    Text("'1.'", "1."),
    Text("'.5'", ".5"),
    Text("'.'", "."),
    Text("'+3'", "+3"),
    Text("'-'", "-"),
    Text("'1_000'", "1_000"),
    Text("'1.0'", "1.0"),
    Text("'3.0'", "3.0"),
    Text("'0.1'", "0.1"),
    Text("'inf'", "inf"),
    Text("'-Infinity'", "-Infinity"),
    Text("'infx'", "infx"),
    Text("'in'", "in"),
    Text("'nan'", "nan"),
    Text("'NaNq'", "NaNq"),
    Text("'IV_MAX'", "9223372036854775807"),
    Text("'IV_MAX+1'", "9223372036854775808"),
    Text("'IV_MIN'", "-9223372036854775808"),
    Text("'IV_MIN-1'", "-9223372036854775809"),
    Text("'2**64'", "18446744073709551616"),
    Text("'2**53+1'", "9007199254740993"),
    Text("'1e400'", "1e400"),
    Text("'0.1e-400'", "0.1e-400")
  ];

  /// <summary>The references, samples of the operators that convert nothing only.</summary>
  private static readonly Sample[] _references = [
    new("[]", Of(IrVariantTag.Sequence, new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.Variant), [])), E(IrType.Array(IrType.Variant), IrVariantTag.Sequence)),
    new("{}", Of(IrVariantTag.Map, new IrCollection(IrCollectionOp.MapNew, IrVariants.PayloadType(IrVariantTag.Map)!, [])), E(IrVariants.PayloadType(IrVariantTag.Map)!, IrVariantTag.Map)),
    new("sub", Of(IrVariantTag.Function, new IrFunctionRef(IrVariants.PayloadType(IrVariantTag.Function)!, "Fn")), E(IrVariants.PayloadType(IrVariantTag.Function)!, IrVariantTag.Function))
  ];

  private static readonly Sample[] _samples = [.. _scalars, .. _references];

  /// <summary>Which samples an operator takes: the scalars, or the references too for those that convert nothing.</summary>
  private enum Domain { Pairs, Scalars, All }

  /// <summary>An operator of the recording: the helper and its code that compute it, the type of the helper's result, the operation of the table, its samples and whether its kind of number is compared.</summary>
  private sealed record Operator(string Name, string Helper, int? Code, IrType Type, DynamicOperation Operation, Domain Domain, bool Numeric = false) {

    public bool Binary => this.Domain == Domain.Pairs;

  }

  private static readonly Operator[] _operators = [
    new("+", PerlHelpers.Arithmetic, 0, IrType.Variant, DynamicOperation.Add, Domain.Pairs, true),
    new("-", PerlHelpers.Arithmetic, 1, IrType.Variant, DynamicOperation.Subtract, Domain.Pairs, true),
    new("*", PerlHelpers.Arithmetic, 2, IrType.Variant, DynamicOperation.Multiply, Domain.Pairs, true),
    new("/", PerlHelpers.Arithmetic, 3, IrType.Variant, DynamicOperation.Divide, Domain.Pairs, true),
    new("%", PerlHelpers.Arithmetic, 4, IrType.Variant, DynamicOperation.Modulo, Domain.Pairs, true),
    new("**", PerlHelpers.Arithmetic, 5, IrType.Variant, DynamicOperation.Power, Domain.Pairs, true),
    new(".", PerlHelpers.Concatenate, null, IrType.String, DynamicOperation.Concatenate, Domain.Pairs),
    new("==", PerlHelpers.NumericCompare, 0, IrType.Bool, DynamicOperation.Equal, Domain.Pairs),
    new("!=", PerlHelpers.NumericCompare, 1, IrType.Bool, DynamicOperation.NotEqual, Domain.Pairs),
    new("<", PerlHelpers.NumericCompare, 2, IrType.Bool, DynamicOperation.Less, Domain.Pairs),
    new("<=", PerlHelpers.NumericCompare, 3, IrType.Bool, DynamicOperation.LessOrEqual, Domain.Pairs),
    new(">", PerlHelpers.NumericCompare, 4, IrType.Bool, DynamicOperation.Greater, Domain.Pairs),
    new(">=", PerlHelpers.NumericCompare, 5, IrType.Bool, DynamicOperation.GreaterOrEqual, Domain.Pairs),
    new("<=>", PerlHelpers.Spaceship, null, IrType.Variant, DynamicOperation.NumericCompare, Domain.Pairs, true),
    new("eq", PerlHelpers.StringCompare, 0, IrType.Bool, DynamicOperation.StringEqual, Domain.Pairs),
    new("ne", PerlHelpers.StringCompare, 1, IrType.Bool, DynamicOperation.StringNotEqual, Domain.Pairs),
    new("lt", PerlHelpers.StringCompare, 2, IrType.Bool, DynamicOperation.StringLess, Domain.Pairs),
    new("le", PerlHelpers.StringCompare, 3, IrType.Bool, DynamicOperation.StringLessOrEqual, Domain.Pairs),
    new("gt", PerlHelpers.StringCompare, 4, IrType.Bool, DynamicOperation.StringGreater, Domain.Pairs),
    new("ge", PerlHelpers.StringCompare, 5, IrType.Bool, DynamicOperation.StringGreaterOrEqual, Domain.Pairs),
    new("cmp", PerlHelpers.Cmp, null, IrType.I64, DynamicOperation.StringCompare, Domain.Pairs, true),
    new("neg", PerlHelpers.Negate, null, IrType.Variant, DynamicOperation.Negate, Domain.Scalars, true),
    new("ToNumber", PerlHelpers.ToNumber, null, IrType.Variant, DynamicOperation.ToNumber, Domain.Scalars, true),
    new("ToString", PerlHelpers.ToString, null, IrType.String, DynamicOperation.ToString, Domain.Scalars),
    new("truthy", PerlHelpers.Truthy, null, IrType.Bool, DynamicOperation.Truthiness, Domain.All),
    new("defined", PerlHelpers.Defined, null, IrType.Bool, DynamicOperation.Defined, Domain.All),
    new("ref", PerlHelpers.Ref, null, IrType.String, DynamicOperation.TypeOf, Domain.All)
  ];

  private static Sample[] SamplesOf(Operator op) => op.Domain == Domain.All ? _samples : _scalars;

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
    return new IrModule("PerlSemantics", [
      new IrFunction("Fn", false, IrType.Variant, [arguments], [], new IrBlock([new IrReturn(Iv(1))])),
      new IrFunction("Sample", false, IrType.Variant, [which], [], new IrBlock([.. made])),
      .. PerlHelpers.All.Values.OrderBy(function => function.Name, StringComparer.Ordinal),
      .. drivers
    ]);
  });

  /// <summary>perl's recording: the outcome by operator and the labels of the operands.</summary>
  private static readonly Lazy<IReadOnlyDictionary<(string Op, string Left, string Right), string>> _recorded = new(() => File.ReadLines(Path.Combine(Fixture, "golden", "operators.golden"))
    .Where(line => line.Length > 0)
    .Select(line => line.Split('\t'))
    .ToDictionary(fields => (fields[0], fields[1], fields[2]), fields => fields[3]));

  /// <summary>An outcome as the comparison reads it: <c>U</c>, a death's message, or the kind and the text, the kind only where the operator's numbers are compared.</summary>
  private static string Canonical(string outcome, bool numeric) {
    if (outcome == "U" || outcome.StartsWith("E:", StringComparison.Ordinal))
      return outcome;
    var text = JsonSerializer.Deserialize<string>(outcome[2..]);
    return numeric ? outcome[..2] + text : text!;
  }

  /// <summary>What the helper of an operator gives, in the canonical form of <see cref="Canonical"/>.</summary>
  private static string Outcome(Func<object?> run, bool numeric) => Outcome(run, numeric, out _);

  private static string Outcome(Func<object?> run, bool numeric, out object? value) {
    try {
      value = run();
    } catch (IrException exception) {
      value = null;
      return ReferenceEquals(exception.Class, IrExceptionClass.InvalidCastException) ? "E:refused" : "E:" + exception.Message;
    }

    return value switch {
      bool flag => flag ? "1" : "",
      long integer => (numeric ? "i:" : "") + integer.ToString(CultureInfo.InvariantCulture),
      ulong integer => (numeric ? "u:" : "") + integer.ToString(CultureInfo.InvariantCulture),
      string text => text,
      double number => (numeric ? "n:" : "") + NumberText(number),
      IrVariant { Tag: IrVariantTag.Undefined } => "U",
      IrVariant { Tag: IrVariantTag.I64, Value: long integer } => (numeric ? "i:" : "") + integer.ToString(CultureInfo.InvariantCulture),
      IrVariant { Tag: IrVariantTag.U64, Value: ulong integer } => (numeric ? "u:" : "") + integer.ToString(CultureInfo.InvariantCulture),
      IrVariant { Tag: IrVariantTag.F64, Value: double number } => (numeric ? "n:" : "") + NumberText(number),
      IrVariant { Tag: IrVariantTag.String, Value: string text } => (numeric ? "s:" : "") + text,
      _ => "unexpected " + value
    };
  }

  /// <summary>An NV's text through the helper, as a test reads a result of the helpers.</summary>
  private static string NumberText(double value) => (string)IrInterpreter.Call(_text.Value, "Text", [value])!;

  private static readonly Lazy<IrModule> _text = new(() => {
    var x = new IrLocal("x", IrType.F64);
    return new IrModule("Text", [.. PerlHelpers.Closure([PerlHelpers.NumberText]), new IrFunction("Text", true, IrType.String, [x], [], new IrBlock([new IrReturn(new IrCall(PerlHelpers.NumberText, IrType.String, [new IrLocalRef(x)]))]))]);
  });

  private static IEnumerable<TestCaseData> Operators() => _operators.Select(op => new TestCaseData(op.Name).SetName($"Operator_{Name(op.Name)}_IsWhatPerlComputes"));

  private static string Name(string op) => op switch {
    "+" => "Plus",
    "-" => "Minus",
    "*" => "Times",
    "/" => "Divide",
    "%" => "Modulus",
    "**" => "Power",
    "." => "Concatenate",
    "==" => "NumericEqual",
    "!=" => "NumericNotEqual",
    "<" => "NumericLess",
    "<=" => "NumericLessOrEqual",
    ">" => "NumericGreater",
    ">=" => "NumericGreaterOrEqual",
    "<=>" => "Spaceship",
    _ => op
  };

  /// <summary>
  /// Every pair of samples gives what perl gave, its IV, UV or NV included; every failure is one the
  /// table's trap states, and every result is of the element the table's result says.
  /// </summary>
  [TestCaseSource(nameof(Operators))]
  public void EveryPair_IsWhatPerlComputes(string name) {
    var index = System.Array.FindIndex(_operators, op => op.Name == name);
    var op = _operators[index];
    var domain = new DynamicFacts(Table.Joins);
    var samples = SamplesOf(op);
    var disagreements = new List<string>();
    for (var i = 0; i < samples.Length; ++i)
      for (var j = 0; j < (op.Binary ? samples.Length : 1); ++j) {
        var (a, b) = (samples[i], op.Binary ? samples[j] : null);
        var right = b?.Element ?? DynamicType.Nothing;
        var recorded = _recorded.Value[(op.Name, a.Label, b?.Label ?? "-")];
        var expected = Canonical(recorded, op.Numeric);
        object[] arguments = op.Binary ? [i, j] : [i];
        var actual = Outcome(() => IrInterpreter.Call(_module.Value, $"Op{index}", arguments), op.Numeric, out var result);
        var what = $"{a.Label} {op.Name} {b?.Label}";
        if (actual.StartsWith("E:", StringComparison.Ordinal))
          Assert.That(Table.Trap(op.Operation, a.Element, right).MayFail, Is.True, $"{what} fails, which the table must state");
        if (actual != expected) {
          disagreements.Add($"{what}: perl gives {recorded}, the helper {actual}");
          continue;
        }

        if (result is not null)
          Assert.That(domain.Contains(DynamicFact.Proven(Table.Result(op.Operation, a.Element, right)), result), Is.True, $"{what} = {result}, the table says {Table.Result(op.Operation, a.Element, right)}");
      }

    Assert.That(disagreements, Is.Empty);
  }

  [Test]
  public void TheRecording_HasEveryCase_AndNoOther() {
    var cases = _operators.SelectMany(op => SamplesOf(op).SelectMany(a => op.Binary ? SamplesOf(op).Select(b => (op.Name, a.Label, b.Label)) : [(op.Name, a.Label, "-")])).ToHashSet();
    Assert.That(_recorded.Value.Keys.ToHashSet().SetEquals(cases), Is.True, "the samples and operators of record.pl are this test's");
  }

  [Test]
  public void TheHelpers_PassTheVerifier_AndCallOnlyHelpers() {
    Assert.That(IrVerifier.Verify(_module.Value), Is.Empty);
    foreach (var helper in PerlHelpers.All.Values) {
      Assert.That(helper.Name, Does.StartWith(PerlHelpers.Prefix));
      Assert.That(IrTree.Nodes(helper.Body).OfType<IrCall>().Select(call => call.Function), Has.All.Matches<string>(PerlHelpers.IsHelper), helper.Name);
    }
  }

  [Test]
  public void Closure_TakesEveryHelperCalled_AndIgnoresOtherNames() {
    Assert.That(PerlHelpers.Closure([PerlHelpers.Concatenate]).Select(function => function.Name),
      Is.EqualTo(new[] { PerlHelpers.Concatenate, PerlHelpers.NumberText, PerlHelpers.ToString }.Order(StringComparer.Ordinal)));
    Assert.That(PerlHelpers.Closure([PerlHelpers.Defined]).Select(function => function.Name), Is.EqualTo(new[] { PerlHelpers.Defined }));
    Assert.That(PerlHelpers.Closure(["Main", "PlyJsAdd"]), Is.Empty);
    Assert.That(() => PerlHelpers.Closure(null!), Throws.ArgumentNullException);
    Assert.That(() => PerlHelpers.IsHelper(null!), Throws.ArgumentNullException);
  }

  /// <summary>The issue's numification edges: a string's number as <c>$x + 0</c> prints it.</summary>
  [TestCase("3abc", "3")]
  [TestCase("abc", "0")]
  [TestCase(" 12 ", "12")]
  [TestCase("0x10", "0")]
  [TestCase("1e3", "1000")]
  [TestCase("inf", "Inf")]
  [TestCase("-nan", "NaN")]
  [TestCase("1.5e1", "15")]
  [TestCase("12\n", "12")]
  [TestCase("  -3.25e-1xyz", "-0.325")]
  [TestCase("Infinity", "Inf")]
  [TestCase("+", "0")]
  public void Numification_IsPerls(string text, string printed) {
    var s = new IrLocal("s", IrType.String);
    var module = new IrModule("Numify", [
      .. PerlHelpers.Closure([PerlHelpers.Arithmetic, PerlHelpers.ToString]),
      new IrFunction("F", true, IrType.String, [s], [], new IrBlock([new IrReturn(new IrCall(PerlHelpers.ToString, IrType.String, [
        new IrCall(PerlHelpers.Arithmetic, IrType.Variant, [I(0), Of(IrVariantTag.String, new IrLocalRef(s)), Iv(0)])]))]))
    ]);
    Assert.That(IrInterpreter.Call(module, "F", [text]), Is.EqualTo(printed));
  }

  /// <summary>The issue's truthiness and equality classes: <c>"0"</c> and the empty string false, <c>"0.0"</c> and <c>"00"</c> true; <c>"1.0" == "1"</c> but not <c>eq</c>; <c>undef</c> 0 or empty by the operator.</summary>
  [Test]
  public void Truthiness_Equality_AndUndef_FollowTheOperator() {
    var v = new IrLocal("v", IrType.Variant);
    var module = new IrModule("Classes", [
      .. PerlHelpers.All.Values,
      new IrFunction("T", true, IrType.Bool, [v], [], new IrBlock([new IrReturn(new IrCall(PerlHelpers.Truthy, IrType.Bool, [new IrLocalRef(v)]))]))
    ]);
    foreach (var (text, truth) in new[] { ("0", false), ("", false), ("0.0", true), ("00", true) })
      Assert.That(IrInterpreter.Call(module, "T", [new IrVariant(IrVariantTag.String, text)]), Is.EqualTo(truth), text);
    Assert.That(Run(new IrCall(PerlHelpers.NumericCompare, IrType.Bool, [I(0), Pv("1.0"), Pv("1")])), Is.EqualTo(true));
    Assert.That(Run(new IrCall(PerlHelpers.StringCompare, IrType.Bool, [I(0), Pv("1.0"), Pv("1")])), Is.EqualTo(false));
    Assert.That(Run(new IrCall(PerlHelpers.ToString, IrType.String, [new IrCall(PerlHelpers.Arithmetic, IrType.Variant, [I(0), Of(IrVariantTag.Undefined, null), Iv(1)])])), Is.EqualTo("1"));
    Assert.That(Run(new IrCall(PerlHelpers.Concatenate, IrType.String, [Of(IrVariantTag.Undefined, null), Pv("a")])), Is.EqualTo("a"));
    Assert.That(Run(new IrCall(PerlHelpers.Concatenate, IrType.String, [Pv("n="), Iv(5)])), Is.EqualTo("n=5"));
  }

  /// <summary>A value's IV where perl wants an integer: an IV itself, a UV's bits, an NV truncated and held at the ends, a NaN 0, a string's number.</summary>
  [Test]
  public void IntegerValue_IsPerlsSvIv() {
    long IvOf(IrExpr value) => (long)Run(new IrCall(PerlHelpers.IntegerValue, IrType.I64, [value]))!;
    Assert.That(IvOf(Iv(-5)), Is.EqualTo(-5L));
    Assert.That(IvOf(Of(IrVariantTag.U64, new IrConst(IrType.U64, -1))), Is.EqualTo(-1L), "a UV's bits");
    Assert.That(IvOf(Nv(-2.7)), Is.EqualTo(-2L), "towards zero");
    Assert.That(IvOf(Nv(2.7)), Is.EqualTo(2L));
    // Above the IVs an NV is a UV's bits, held at UV_MAX; below them IV_MIN (pack 'q' of the value in perl 5.42).
    Assert.That(IvOf(Nv(9.3e18)), Is.EqualTo(-9146744073709551616L), "a UV's bits");
    Assert.That(IvOf(Nv(1e30)), Is.EqualTo(-1L), "UV_MAX");
    Assert.That(IvOf(Nv(double.PositiveInfinity)), Is.EqualTo(-1L), "UV_MAX");
    Assert.That(IvOf(Nv(-1e30)), Is.EqualTo(long.MinValue), "held at the bottom");
    Assert.That(IvOf(Nv(double.NaN)), Is.EqualTo(0L));
    Assert.That(IvOf(Pv("12abc")), Is.EqualTo(12L), "a string's leading number");
    Assert.That(IvOf(Of(IrVariantTag.Undefined, null)), Is.EqualTo(0L));
  }

  /// <summary><c>++</c>: the magic increment of letters then digits, one added to a number, a numeric string and <c>undef</c>.</summary>
  [TestCase("az", "ba")]
  [TestCase("Zz", "AAa")]
  [TestCase("zz", "aaa")]
  [TestCase("a9", "b0")]
  [TestCase("Az99", "Ba00")]
  [TestCase("zz99", "aaa00")]
  [TestCase("9", "10", Description = "a number counts as one")]
  [TestCase("", "1", Description = "the empty string is no magic")]
  [TestCase("a-b", "1", Description = "not letters then digits: its number 0, plus one")]
  [TestCase("9a", "10", Description = "digits then letters: its number 9, plus one")]
  public void AutoIncrement_OfAString_IsPerls(string before, string after)
    => Assert.That(Run(new IrCall(PerlHelpers.ToString, IrType.String, [new IrCall(PerlHelpers.AutoIncrement, IrType.Variant, [Pv(before)])])), Is.EqualTo(after));

  [Test]
  public void AutoIncrement_OfANumber_AddsOne() {
    string Inc(IrExpr value) => (string)Run(new IrCall(PerlHelpers.ToString, IrType.String, [new IrCall(PerlHelpers.AutoIncrement, IrType.Variant, [value])]))!;
    Assert.That(Inc(Iv(41)), Is.EqualTo("42"));
    Assert.That(Inc(Nv(1.5)), Is.EqualTo("2.5"));
    Assert.That(Inc(Of(IrVariantTag.Undefined, null)), Is.EqualTo("1"));
    Assert.That(Inc(Iv(long.MaxValue)), Is.EqualTo("9223372036854775808"), "an IV past its top becomes a UV");
  }

  private static object? Run(IrExpr expression) {
    var module = new IrModule("Run", [.. PerlHelpers.All.Values, new IrFunction("F", true, expression.Type, [], [], new IrBlock([new IrReturn(expression)]))]);
    return IrInterpreter.Call(module, "F", []);
  }

  /// <summary>An object, whose class <c>ref</c> would name, and a reference converted are refused.</summary>
  [Test]
  public void References_AreRefused() {
    var objectSample = Of(IrVariantTag.Object, new IrNew(IrType.Object(UnionCases.Box), UnionCases.Box.Constructors[0], []));
    IrModule Module(IrExpr expression) => new("Refused", [UnionCases.BoxConstructor(), .. PerlHelpers.All.Values, new IrFunction("F", true, expression.Type, [], [], new IrBlock([new IrReturn(expression)]))]) { Types = [UnionCases.Box] };
    foreach (var expression in new IrExpr[] {
      new IrCall(PerlHelpers.Ref, IrType.String, [objectSample]),
      new IrCall(PerlHelpers.ToString, IrType.String, [objectSample]),
      new IrCall(PerlHelpers.ToNumber, IrType.Variant, [_references[0].Value])
    }) {
      var exception = Assert.Throws<IrException>(() => IrInterpreter.Call(Module(expression), "F", []))!;
      Assert.That(exception.Message, Is.EqualTo(PerlHelpers.RefusedMessage));
    }

    Assert.That(IrInterpreter.Call(Module(new IrCall(PerlHelpers.Truthy, IrType.Bool, [objectSample])), "F", []), Is.EqualTo(true));
  }

  /// <summary>The kinds of operand the typed expansions cover, with values of each that the recording's samples hold.</summary>
  private static readonly Dictionary<string, (IrType Type, object[] Values)> _kinds = new() {
    ["f64"] = (IrType.F64, [0.0, -0.0, 1.5, -1.5, 3.0, 9007199254740992.0, 1e20, double.NaN, double.PositiveInfinity, double.NegativeInfinity]),
    ["i64"] = (IrType.I64, [0L, 1L, -1L, 7L, long.MaxValue, long.MinValue]),
    ["i32"] = (IrType.I32, [7, 0, -1, int.MinValue, int.MaxValue]),
    ["str"] = (IrType.String, ["", "0", "0.0", "a", "b", "3abc", "1e3", " 12 "]),
    ["bool"] = (IrType.Bool, [true, false]),
    ["u64"] = (IrType.U64, [9223372036854775808UL, 18446744073709551615UL])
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

    Assert.That(Expected(op.Operation, leftKind, rightKind), Is.True, "the table expands a pair it should leave to the helper");
    Assert.That(expanded.Type, Is.EqualTo(Table.Result(op.Operation, leftElement, rightElement).ToIrType()));
    IrExpr Box(IrLocal local) => Of(IrVariants.TagOf(local.Type)!.Value, new IrLocalRef(local));
    IrLocal[] parameters = b is null ? [a] : [a, b];
    var helper = new IrCall(op.Helper, op.Type, [.. op.Code is { } code ? [I(code)] : System.Array.Empty<IrExpr>(), .. parameters.Select(Box)]);
    var module = new IrModule("Expansion", [
      .. PerlHelpers.Closure([op.Helper]),
      new IrFunction("H", true, op.Type, parameters, [], new IrBlock([new IrReturn(helper)])),
      new IrFunction("E", true, expanded.Type, parameters, [], new IrBlock([new IrReturn(expanded)]))
    ]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var rightValues = b is null ? new object?[] { null } : _kinds[rightKind].Values;
    foreach (var x in leftValues)
      foreach (var y in rightValues) {
        object[] arguments = y is null ? [x] : [x, y];
        Assert.That(Outcome(() => IrInterpreter.Call(module, "E", arguments), true), Is.EqualTo(Outcome(() => IrInterpreter.Call(module, "H", arguments), true)), $"{x} {name} {y}");
      }
  }

  /// <summary>Whether the table should expand an operation on two exact kinds.</summary>
  private static bool Expected(DynamicOperation operation, string left, string right) {
    var integers = left is "i64" or "i32" && right is "i64" or "i32";
    var numbers = left is "i64" or "i32" or "f64" && right is "i64" or "i32" or "f64";
    var printed = (string kind) => kind is "i64" or "i32" or "str" or "bool" or "u64";
    return operation switch {
      DynamicOperation.Concatenate => printed(left) && printed(right),
      DynamicOperation.ToString => printed(left),
      DynamicOperation.Truthiness or DynamicOperation.Defined or DynamicOperation.TypeOf => true,
      DynamicOperation.Equal or DynamicOperation.NotEqual or DynamicOperation.Less or DynamicOperation.LessOrEqual
        or DynamicOperation.Greater or DynamicOperation.GreaterOrEqual => numbers,
      DynamicOperation.NumericCompare => integers,
      DynamicOperation.StringEqual or DynamicOperation.StringNotEqual or DynamicOperation.StringLess or DynamicOperation.StringLessOrEqual
        or DynamicOperation.StringGreater or DynamicOperation.StringGreaterOrEqual or DynamicOperation.StringCompare => left == "str" && right == "str",
      DynamicOperation.Divide => left == "f64" && right is "f64" or "i64" or "i32",
      DynamicOperation.Negate => left == "f64",
      DynamicOperation.ToNumber => left is "i64" or "i32",
      // Two i32 can neither sum nor multiply past the IVs; an i64 can.
      DynamicOperation.Add or DynamicOperation.Subtract or DynamicOperation.Multiply => left == "i32" && right == "i32",
      _ => false
    };
  }

  private static DynamicType Iv(long min, long max) => DynamicType.Exact(IrType.I64, null, new ValueRange(min, max));

  [TestCase(DynamicOperation.Add, 0, 10, 0, 10, 0, 20)]
  [TestCase(DynamicOperation.Subtract, 0, 10, 1, 3, -3, 9)]
  [TestCase(DynamicOperation.Multiply, -3, 4, -5, 2, -20, 15)]
  [TestCase(DynamicOperation.Add, long.MaxValue - 1, long.MaxValue - 1, 1, 1, long.MaxValue, long.MaxValue, Description = "on the largest IV")]
  [TestCase(DynamicOperation.Subtract, long.MinValue + 1, long.MinValue + 1, 1, 1, long.MinValue, long.MinValue, Description = "on the smallest IV")]
  public void Result_OfIvsWhoseRangesFit_IsAnIvOfTheirRange(DynamicOperation operation, long a, long b, long c, long d, long min, long max) {
    var result = Table.Result(operation, Iv(a, b), Iv(c, d));
    Assert.That(result, Is.EqualTo(Iv(min, max)));
    var x = new IrLocal("x", IrType.I64);
    var y = new IrLocal("y", IrType.I64);
    Assert.That(Table.Expand(operation, new IrLocalRef(x), Iv(a, b), new IrLocalRef(y), Iv(c, d)), Is.InstanceOf<IrBinary>().And.Property(nameof(IrExpr.Type)).EqualTo(IrType.I64));
  }

  [TestCase(DynamicOperation.Add, long.MaxValue, long.MaxValue, 1, 1, Description = "just past the largest IV: a UV")]
  [TestCase(DynamicOperation.Subtract, long.MinValue, long.MinValue, 1, 1, Description = "just past the smallest IV: an NV")]
  [TestCase(DynamicOperation.Multiply, 3037000500, 3037000500, 3037000500, 3037000500, Description = "a square past the IVs")]
  [TestCase(DynamicOperation.Multiply, long.MinValue, long.MaxValue, long.MinValue, long.MaxValue, Description = "every IV")]
  public void Result_OfIvsThatMayOverflow_StaysANumber(DynamicOperation operation, long a, long b, long c, long d) {
    var number = DynamicType.Union(Table.Joins, E(IrType.I64), E(IrType.U64), E(IrType.F64));
    Assert.That(Table.Result(operation, Iv(a, b), Iv(c, d)).ToString(), Is.EqualTo(number.ToString()));
    Assert.That(Table.Expand(operation, new IrLocalRef(new IrLocal("x", IrType.I64)), Iv(a, b), new IrLocalRef(new IrLocal("y", IrType.I64)), Iv(c, d)), Is.Null);
  }

  [Test]
  public void Result_OfAUvOrAnNvInRange_StaysANumber() {
    var number = DynamicType.Union(Table.Joins, E(IrType.I64), E(IrType.U64), E(IrType.F64)).ToString();
    Assert.That(Table.Result(DynamicOperation.Add, DynamicType.Exact(IrType.U64, null, new ValueRange(0, 1)), Iv(0, 1)).ToString(), Is.EqualTo(number), "a UV");
    Assert.That(Table.Result(DynamicOperation.Add, _nv, Iv(0, 1)).ToString(), Is.EqualTo(number), "an NV");
    Assert.That(Table.Result(DynamicOperation.Add, E(IrType.I32, IrVariantTag.I32), E(IrType.I32, IrVariantTag.I32)), Is.EqualTo(Iv(2L * int.MinValue, 2L * int.MaxValue)), "two i32");
  }

  [Test]
  public void Result_FollowsTheKindsOfTheOperands() {
    var number = DynamicType.Union(Table.Joins, E(IrType.I64), E(IrType.U64), E(IrType.F64));
    var integer = DynamicType.Union(Table.Joins, E(IrType.I64), E(IrType.U64));
    var uv = E(IrType.U64, IrVariantTag.U64);
    var undef = DynamicType.Optional(DynamicType.Nothing, DynamicMissing.Undefined);
    Assert.That(Table.Result(DynamicOperation.Add, _iv, _iv).ToString(), Is.EqualTo(number.ToString()), "an IV sum may leave the IVs");
    Assert.That(Table.Result(DynamicOperation.Divide, _nv, _pv), Is.EqualTo(E(IrType.F64)), "an NV dividend");
    Assert.That(Table.Result(DynamicOperation.Divide, _iv, _nv).ToString(), Is.EqualTo(number.ToString()));
    Assert.That(Table.Result(DynamicOperation.Negate, undef, DynamicType.Nothing), Is.EqualTo(E(IrType.F64)));
    Assert.That(Table.Result(DynamicOperation.Negate, E(IrType.Bool), DynamicType.Nothing).ToString(), Is.EqualTo(integer.ToString()), "the smallest IV negates to a UV");
    Assert.That(Table.Result(DynamicOperation.Negate, uv, DynamicType.Nothing).ToString(), Is.EqualTo(DynamicType.Union(Table.Joins, E(IrType.I64), E(IrType.F64)).ToString()), "a UV negates to the smallest IV or an NV");
    Assert.That(Table.Result(DynamicOperation.Negate, _pv, DynamicType.Nothing).ToString(), Is.EqualTo(DynamicType.Union(Table.Joins, E(IrType.I64), E(IrType.U64), E(IrType.F64), E(IrType.String)).ToString()), "a string's sign turned");
    Assert.That(Table.Result(DynamicOperation.Negate, DynamicType.Union(Table.Joins, _iv, _nv), DynamicType.Nothing).ToString(), Is.EqualTo(number.ToString()));
    Assert.That(Table.Result(DynamicOperation.ToNumber, E(IrType.I32), DynamicType.Nothing), Is.EqualTo(E(IrType.I64)));
    Assert.That(Table.Result(DynamicOperation.ToNumber, undef, DynamicType.Nothing), Is.EqualTo(E(IrType.F64)));
    Assert.That(Table.Result(DynamicOperation.ToNumber, uv, DynamicType.Nothing), Is.EqualTo(E(IrType.U64)));
    Assert.That(Table.Result(DynamicOperation.ToNumber, DynamicType.Union(Table.Joins, _iv, uv), DynamicType.Nothing).ToString(), Is.EqualTo(integer.ToString()));
    Assert.That(Table.Result(DynamicOperation.ToNumber, _nv, DynamicType.Nothing).ToString(), Is.EqualTo(number.ToString()), "an NV that is an integer becomes an IV");
    Assert.That(Table.Result(DynamicOperation.NumericCompare, _iv, E(IrType.Bool)), Is.EqualTo(E(IrType.I64)));
    Assert.That(Table.Result(DynamicOperation.NumericCompare, uv, _iv), Is.EqualTo(E(IrType.I64)), "integers are ordered");
    Assert.That(Table.Result(DynamicOperation.NumericCompare, _iv, _nv), Is.EqualTo(DynamicType.Optional(E(IrType.I64), DynamicMissing.Undefined)), "a NaN is unordered");
    Assert.That(Table.Result(DynamicOperation.StringCompare, _iv, _nv), Is.EqualTo(E(IrType.I64)));
    Assert.That(Table.Result(DynamicOperation.StringLess, _iv, _nv), Is.EqualTo(E(IrType.Bool)));
    Assert.That(Table.Result(DynamicOperation.TypeOf, DynamicType.Variant, DynamicType.Nothing), Is.EqualTo(E(IrType.String)));
    Assert.That(Table.Result(DynamicOperation.Index, _iv, _iv), Is.EqualTo(DynamicType.Variant), "what the table does not state");
    Assert.That(Table.Language, Is.EqualTo("perl"));
    Assert.That(Table.Joins.Join(IrType.I32, IrType.I64), Is.EqualTo(IrType.I64), "one IV");
    Assert.That(Table.Joins.Join(IrType.F32, IrType.F64), Is.EqualTo(IrType.F64), "one NV");
    Assert.That(Table.Joins.Join(IrType.I64, IrType.F64), Is.Null, "an IV and an NV stay apart");
    Assert.That(Table.Joins.Join(IrType.U64, IrType.U64), Is.EqualTo(IrType.U64), "one UV");
    Assert.That(Table.Joins.Join(IrType.I64, IrType.U64), Is.Null, "an IV and a UV stay apart");
    Assert.That(Table.Joins.Join(IrType.U64, IrType.I32), Is.Null);
    Assert.That(Table.Joins.Join(IrType.Enum(new IrEnumType("C", IrType.I32, [new("A", 0)])), IrType.I32), Is.Null, "an enum");
    Assert.That(() => Table.Result(DynamicOperation.Add, null!, _iv), Throws.ArgumentNullException);
    Assert.That(() => Table.Result(DynamicOperation.Add, _iv, null!), Throws.ArgumentNullException);
  }

  [Test]
  public void Trap_StatesDeathsAndRefusals() {
    var undef = DynamicType.Optional(DynamicType.Nothing, DynamicMissing.Undefined);
    var array = _references[0].Element;
    Assert.That(Table.Trap(DynamicOperation.Divide, _nv, _nv), Is.EqualTo(PerlSemantics.DivisionByZero));
    Assert.That(Table.Trap(DynamicOperation.Modulo, _iv, _iv), Is.EqualTo(PerlSemantics.DivisionByZero));
    Assert.That(Table.Trap(DynamicOperation.Add, _iv, _iv), Is.EqualTo(DynamicTrap.None), "a sum beyond the IVs is a UV or an NV");
    Assert.That(Table.Trap(DynamicOperation.Add, undef, _pv), Is.EqualTo(DynamicTrap.None), "a string's number");
    Assert.That(Table.Trap(DynamicOperation.Add, _iv, array), Is.EqualTo(PerlSemantics.Refused), "a reference's number is its address");
    Assert.That(Table.Trap(DynamicOperation.Negate, _iv, DynamicType.Nothing), Is.EqualTo(DynamicTrap.None), "the smallest IV negates to a UV");
    Assert.That(Table.Trap(DynamicOperation.Equal, _iv, _pv), Is.EqualTo(DynamicTrap.None));
    Assert.That(Table.Trap(DynamicOperation.Equal, _iv, array), Is.EqualTo(PerlSemantics.Refused));
    Assert.That(Table.Trap(DynamicOperation.Concatenate, _pv, _nv), Is.EqualTo(DynamicTrap.None));
    Assert.That(Table.Trap(DynamicOperation.Concatenate, _pv, array), Is.EqualTo(PerlSemantics.Refused), "a reference's text is its address");
    Assert.That(Table.Trap(DynamicOperation.Truthiness, array, DynamicType.Nothing), Is.EqualTo(DynamicTrap.None));
    Assert.That(Table.Trap(DynamicOperation.Defined, DynamicType.Variant, DynamicType.Nothing), Is.EqualTo(DynamicTrap.None));
    Assert.That(Table.Trap(DynamicOperation.Call, array, DynamicType.Nothing), Is.EqualTo(PerlSemantics.Refused), "what the table does not state");
    Assert.That(Table.Trap(DynamicOperation.Concatenate, DynamicType.Nominal(UnionCases.Box), _pv), Is.EqualTo(PerlSemantics.Refused), "an object");
    Assert.That(Table.Trap(DynamicOperation.ToString, E(IrType.Enum(new IrEnumType("C", IrType.I32, [new("A", 0)]))), DynamicType.Nothing), Is.EqualTo(PerlSemantics.Refused), "an enum, no kind of Perl's");
    Assert.That(Table.Trap(DynamicOperation.ToString, E(IrType.Array(IrType.I32)), DynamicType.Nothing), Is.EqualTo(PerlSemantics.Refused), "an array of integers");
    Assert.That(Table.Trap(DynamicOperation.ToString, DynamicType.Union(Table.Joins, _iv, _pv), DynamicType.Nothing), Is.EqualTo(DynamicTrap.None), "a union of scalars");
    Assert.That(Table.Trap(DynamicOperation.Multiply, _nv, undef), Is.EqualTo(DynamicTrap.None), "undef on the right");
    Assert.That(() => Table.Trap(DynamicOperation.Add, null!, _iv), Throws.ArgumentNullException);
    Assert.That(() => Table.Trap(DynamicOperation.Add, _iv, null!), Throws.ArgumentNullException);
  }

  [Test]
  public void Expand_RefusesWhatIsNotExact_AndChecksItsArguments() {
    var x = new IrLocalRef(new IrLocal("x", IrType.F64));
    var v = new IrLocalRef(new IrLocal("v", IrType.Variant));
    Assert.That(Table.Expand(DynamicOperation.Concatenate, v, DynamicType.Variant, x, E(IrType.F64)), Is.Null);
    Assert.That(Table.Expand(DynamicOperation.ToString, x, E(IrType.F64), null, DynamicType.Nothing), Is.Null, "an NV's text is the helper's");
    Assert.That(Table.Expand(DynamicOperation.TypeOf, v, _references[0].Element, null, DynamicType.Nothing), Is.EqualTo(new IrStrConst("ARRAY")));
    Assert.That(Table.Expand(DynamicOperation.TypeOf, v, _references[1].Element, null, DynamicType.Nothing), Is.EqualTo(new IrStrConst("HASH")));
    Assert.That(Table.Expand(DynamicOperation.TypeOf, v, _references[2].Element, null, DynamicType.Nothing), Is.EqualTo(new IrStrConst("CODE")));
    Assert.That(Table.Expand(DynamicOperation.TypeOf, v, E(IrVariants.RootObjectType, IrVariantTag.Object), null, DynamicType.Nothing), Is.Null, "an object's class");
    Assert.That(Table.Expand(DynamicOperation.TypeOf, v, DynamicType.Variant, null, DynamicType.Nothing), Is.Null);
    Assert.That(Table.Expand(DynamicOperation.TypeOf, v, E(IrType.Array(IrType.I32)), null, DynamicType.Nothing), Is.Null, "a type Perl has no kind of");
    Assert.That(Table.Expand(DynamicOperation.Add, x, E(IrType.F64), x, E(IrType.F64)), Is.Null, "an NV that is an integer takes the IVs");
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
    Assert.That(Table.Classify(new IrCall(PerlHelpers.Arithmetic, IrType.Variant, [I(6), a, a])), Is.Null, "no such code");
    Assert.That(Table.Classify(new IrCall(PerlHelpers.NumericCompare, IrType.Bool, [I(-1), a, a])), Is.Null);
    Assert.That(Table.Classify(new IrCall(PerlHelpers.StringCompare, IrType.Bool, [I(6), a, a])), Is.Null);
    Assert.That(Table.Classify(new IrCall(PerlHelpers.Arithmetic, IrType.Variant, [new IrLocalRef(new IrLocal("k", IrType.I32)), a, a])), Is.Null, "a code that is no constant");
    Assert.That(Table.Classify(new IrCall(PerlHelpers.Numify, IrType.Variant, [a])), Is.Null, "an inner helper");
    Assert.That(Table.Classify(new IrCall("Other", IrType.Variant, [a])), Is.Null);
    Assert.That(() => Table.Classify(null!), Throws.ArgumentNullException);
  }

  [Test]
  public void Names_ArePerlsKinds_AndHelpersItsPlyPlFunctions() {
    Assert.That(Table.Name((DynamicExact)E(IrType.I32)), Is.EqualTo("IV"));
    Assert.That(Table.Name((DynamicExact)E(IrType.F64)), Is.EqualTo("NV"));
    Assert.That(Table.Name((DynamicExact)E(IrType.U64, IrVariantTag.U64)), Is.EqualTo("UV"));
    Assert.That(Table.Name((DynamicExact)E(IrType.String)), Is.EqualTo("PV"));
    Assert.That(Table.Name((DynamicExact)E(IrType.Bool)), Is.EqualTo("Boolean"));
    Assert.That(Table.Name((DynamicExact)_references[0].Element), Is.EqualTo("ARRAY"));
    Assert.That(Table.Name((DynamicExact)_references[1].Element), Is.EqualTo("HASH"));
    Assert.That(Table.Name((DynamicExact)_references[2].Element), Is.EqualTo("CODE"));
    Assert.That(Table.Name((DynamicExact)E(IrVariants.RootObjectType, IrVariantTag.Object)), Is.EqualTo("Object"));
    Assert.That(Table.Name((DynamicExact)E(IrType.Array(IrType.I32))), Is.EqualTo(IrType.Array(IrType.I32).ToString()), "a type Perl has no kind of");
    Assert.That(Table.IsHelper(PerlHelpers.Arithmetic) && Table.IsHelper(PerlHelpers.Numify), Is.True);
    Assert.That(Table.IsHelper("PlyPl") || Table.IsHelper("PlyJsAdd"), Is.False);
    Assert.That(() => Table.Name(null!), Throws.ArgumentNullException);
  }

  /// <summary>perl, run again on the recorder, still writes the sealed recording.</summary>
  [Test, Category("EndToEnd")]
  public void TheRecording_IsWhatPerlComputes() {
    var start = new ProcessStartInfo("perl", [Path.Combine(Fixture, "record.pl")]) { RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEnd();
    var error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, error);
    Assert.That(output.ReplaceLineEndings("\n"), Is.EqualTo(File.ReadAllText(Path.Combine(Fixture, "golden", "operators.golden")).ReplaceLineEndings("\n")));
  }

}
