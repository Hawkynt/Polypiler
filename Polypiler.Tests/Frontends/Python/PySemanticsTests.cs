using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Analysis.Dynamic;
using Polypiler.Core.Frontends.Python;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.Frontends.Python.Semantics;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Backends.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// Python's semantics table and its helpers (#1594, ADR 0300 decision 4), checked against CPython:
/// every operator of the table on every pair of the sample values runs through the helpers in the
/// interpreter and must give what CPython gave on the same values - the type and the repr of the
/// result, or the class of the exception and, for a <c>TypeError</c> or a <c>ZeroDivisionError</c>, its message - as the sealed
/// recording <c>tests/fixtures/python/semantics/golden/operators.golden</c> holds it. Two differences are
/// allowed and documented: a negative number to a fractional power raises <c>ArithmeticError</c> where
/// CPython gives a complex, and a float power may be one unit in the last place from C's <c>pow</c>.
/// Every failure is one the table's trap states, every result of the element the table's result says,
/// the typed expansions compute what the helpers compute, and the table classifies every call of a helper.
/// </summary>
[TestFixture]
public sealed class PySemanticsTests {

  private static readonly PySemantics Table = PySemantics.Instance;

  private static readonly string Fixture = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "python", "semantics");

  [Test]
  public void TheFrontend_NamesTheTable() {
    Assert.That(PythonFrontend.Semantics, Is.SameAs(Table));
    Assert.That(Table.Language, Is.EqualTo("python"));
  }

  #region Samples and operators

  private static IrConst I(int value) => new(IrType.I32, value);

  private static IrConst D(double value) => new(IrType.F64, BitConverter.DoubleToInt64Bits(value));

  private static IrExpr Of(IrVariantTag tag, IrExpr? payload) => new IrVariantOf(tag, payload);

  private static IrExpr Int(BigInteger value) => Of(IrVariantTag.BigInt, new IrBigConst(value));

  private static IrExpr Float(double value) => Of(IrVariantTag.F64, D(value));

  private static IrExpr Text(string value) => Of(IrVariantTag.String, new IrStrConst(value));

  private static IrExpr Items(params IrExpr[] elements) => new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.Variant), elements);

  private static IrExpr List(params IrExpr[] elements) => Of(IrVariantTag.Sequence, Items(elements));

  private static IrExpr Tuple(params IrExpr[] elements) => new IrCall(PyHelpers.MakeTuple, IrType.Variant, [Items(elements)]);

  private static IrExpr None => Of(IrVariantTag.Null, null);

  private static DynamicType E(IrType type, IrVariantTag? tag = null) => DynamicType.Exact(type, tag);

  /// <summary>A sample value: the label CPython's recording names its value by, the IR that makes it and its element of the lattice.</summary>
  private sealed record Sample(string Label, IrExpr Value, DynamicType Element) {

    /// <summary>The name of the case; an alias of a recorded value carried by another tag differs from its label.</summary>
    public string Name { get; init; } = Label;

    /// <summary>Whether CPython leaves its identity to the implementation: a number, a string or a tuple.</summary>
    public bool Immutable { get; init; }

    /// <summary>An <c>int</c> of more than one bit, which CPython cannot raise to a power beyond 2**64.</summary>
    public bool Wide { get; init; }

    /// <summary>An exponent beyond 2**63.</summary>
    public bool Huge { get; init; }

  }

  private static readonly DynamicType _int = E(IrType.BigInt);
  private static readonly DynamicType _float = E(IrType.F64);
  private static readonly DynamicType _str = E(IrType.String);
  private static readonly DynamicType _list = DynamicType.OfTag(IrVariantTag.Sequence);
  private static readonly DynamicType _tuple = E(PyHelpers.TupleType);

  /// <summary>The samples, in the order of <c>record.py</c>, then values of the narrower integer tags that stand for recorded ones.</summary>
  private static readonly Sample[] _samples = [
    new("None", None, DynamicType.Optional(DynamicType.Nothing, DynamicMissing.Null)),
    new("True", Of(IrVariantTag.Bool, new IrConst(IrType.Bool, 1)), E(IrType.Bool)),
    new("False", Of(IrVariantTag.Bool, new IrConst(IrType.Bool, 0)), E(IrType.Bool)),
    new("0", Int(0), _int) { Immutable = true },
    new("1", Int(1), _int) { Immutable = true },
    new("-7", Int(-7), _int) { Immutable = true, Wide = true },
    new("3", Int(3), _int) { Immutable = true, Wide = true },
    new("2**64", Int(BigInteger.Pow(2, 64)), _int) { Immutable = true, Wide = true, Huge = true },
    new("-2**70", Int(-BigInteger.Pow(2, 70)), _int) { Immutable = true, Wide = true },
    new("0.0", Float(0.0), _float) { Immutable = true },
    new("-0.0", Float(-0.0), _float) { Immutable = true },
    new("1.5", Float(1.5), _float) { Immutable = true },
    new("-2.5", Float(-2.5), _float) { Immutable = true },
    new("1e16", Float(1e16), _float) { Immutable = true },
    new("1e-05", Float(1e-05), _float) { Immutable = true },
    new("inf", Float(double.PositiveInfinity), _float) { Immutable = true },
    new("-inf", Float(double.NegativeInfinity), _float) { Immutable = true },
    new("nan", Float(double.NaN), _float) { Immutable = true },
    new("''", Text(""), _str) { Immutable = true },
    new("'a'", Text("a"), _str) { Immutable = true },
    new("'ab'", Text("ab"), _str) { Immutable = true },
    new("' 12 '", Text(" 12 "), _str) { Immutable = true },
    new("'1.5'", Text("1.5"), _str) { Immutable = true },
    new("'%s'", Text("%s"), _str) { Immutable = true },
    new("\"it's\"", Text("it's"), _str) { Immutable = true },
    new("[]", List(), _list),
    new("[1, 'a']", List(Int(1), Text("a")), _list),
    new("[None, 2.5]", List(None, Float(2.5)), _list),
    new("()", Tuple(), _tuple) { Immutable = true },
    new("(1,)", Tuple(Int(1)), _tuple) { Immutable = true },
    new("(1, 'a')", Tuple(Int(1), Text("a")), _tuple) { Immutable = true },
    new("-7", Of(IrVariantTag.I32, I(-7)), E(IrType.I32, IrVariantTag.I32)) { Name = "i32:-7", Immutable = true, Wide = true },
    new("1", Of(IrVariantTag.I16, new IrConst(IrType.I16, 1)), E(IrType.I16, IrVariantTag.I16)) { Name = "i16:1", Immutable = true },
    new("0", Of(IrVariantTag.U8, new IrConst(IrType.U8, 0)), E(IrType.U8, IrVariantTag.U8)) { Name = "u8:0", Immutable = true }
  ];

  private static readonly int _recorded = 31;

  /// <summary>An operator of the recording: the helper and its code that compute it, the type of the helper's result and the operation of the table, if it has one.</summary>
  private sealed record Operator(string Name, string Helper, int? Code, IrType Type, DynamicOperation? Operation, bool Binary);

  private static readonly Operator[] _operators = [
    new("+", PyHelpers.Add, null, IrType.Variant, DynamicOperation.Add, true),
    new("-", PyHelpers.Subtract, null, IrType.Variant, DynamicOperation.Subtract, true),
    new("*", PyHelpers.Multiply, null, IrType.Variant, DynamicOperation.Multiply, true),
    new("/", PyHelpers.TrueDivide, null, IrType.Variant, DynamicOperation.Divide, true),
    new("//", PyHelpers.FloorDivide, null, IrType.Variant, DynamicOperation.IntegerDivide, true),
    new("%", PyHelpers.Modulo, null, IrType.Variant, DynamicOperation.Modulo, true),
    new("**", PyHelpers.Power, null, IrType.Variant, DynamicOperation.Power, true),
    new("&", PyHelpers.Bits, 0, IrType.Variant, DynamicOperation.And, true),
    new("|", PyHelpers.Bits, 1, IrType.Variant, DynamicOperation.Or, true),
    new("^", PyHelpers.Bits, 2, IrType.Variant, DynamicOperation.Xor, true),
    new("==", PyHelpers.Eq, null, IrType.Bool, DynamicOperation.Equal, true),
    new("!=", PyHelpers.Compare, 5, IrType.Bool, DynamicOperation.NotEqual, true),
    new("<", PyHelpers.Compare, 0, IrType.Bool, DynamicOperation.Less, true),
    new("<=", PyHelpers.Compare, 1, IrType.Bool, DynamicOperation.LessOrEqual, true),
    new(">", PyHelpers.Compare, 2, IrType.Bool, DynamicOperation.Greater, true),
    new(">=", PyHelpers.Compare, 3, IrType.Bool, DynamicOperation.GreaterOrEqual, true),
    new("is", PyHelpers.Is, null, IrType.Bool, null, true),
    new("neg", PyHelpers.Negate, null, IrType.Variant, DynamicOperation.Negate, false),
    new("pos", PyHelpers.Positive, null, IrType.Variant, null, false),
    new("~", PyHelpers.Invert, null, IrType.Variant, DynamicOperation.Not, false),
    new("not", PyHelpers.Truthy, null, IrType.Bool, null, false),
    new("bool", PyHelpers.Truthy, null, IrType.Bool, DynamicOperation.Truthiness, false),
    new("str", PyHelpers.Str, null, IrType.String, DynamicOperation.ToString, false),
    new("int", PyHelpers.ToInt, null, IrType.BigInt, null, false),
    new("float", PyHelpers.ToFloat, null, IrType.F64, DynamicOperation.ToNumber, false)
  ];

  private static IrExpr BoxOf(IrExpr value) => value.Type.IsVariant ? value : Of(IrVariants.TagOf(value.Type)!.Value, value);

  /// <summary>
  /// The module: every helper, the samples by their index, and a function per operator that applies its
  /// helper to two samples and gives the tag, the type and the repr of the result as <c>tag|type:repr</c>.
  /// </summary>
  private static readonly Lazy<IrModule> _module = new(() => {
    var which = new IrLocal("which", IrType.I32);
    var left = new IrLocal("i", IrType.I32);
    var right = new IrLocal("j", IrType.I32);
    var result = new IrLocal("r", IrType.Variant);
    IrExpr SampleOf(IrLocal index) => new IrCall("Sample", IrType.Variant, [new IrLocalRef(index)]);
    var made = _samples.Select((sample, index) => (IrStmt)new IrIf(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(which), I(index)), new IrBlock([new IrReturn(sample.Value)]), null))
      .Append(new IrReturn(None));
    var shown = new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [
      new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [new IrVariantTagOf(new IrLocalRef(result))]), new IrStrConst("|"),
      new IrCall(PyHelpers.TypeName, IrType.String, [new IrLocalRef(result)]), new IrStrConst(":"), new IrCall(PyHelpers.Repr, IrType.String, [new IrLocalRef(result)])
    ]);
    var drivers = _operators.Select((op, index) => {
      IrExpr call = new IrCall(op.Helper, op.Type, [.. op.Code is { } code ? [I(code)] : Array.Empty<IrExpr>(), SampleOf(left), .. op.Binary ? [SampleOf(right)] : Array.Empty<IrExpr>()]);
      if (op.Name == "not")
        call = new IrUnary(IrUnaryOp.LogicalNot, call);
      return new IrFunction($"Op{index}", true, IrType.String, op.Binary ? [left, right] : [left], [result],
        new IrBlock([new IrDeclare(result, BoxOf(call)), new IrReturn(shown)]));
    });
    var functions = PyHelpers.All.Values.OrderBy(function => function.Name, StringComparer.Ordinal).ToList();
    return new IrModule("PySemantics", [
      new IrFunction("Sample", false, IrType.Variant, [which], [], new IrBlock([.. made])),
      .. functions,
      .. drivers
    ], PyHelpers.Constants(functions)) { Types = [.. PyHelpers.Types(functions)] };
  });

  /// <summary>CPython's recording: the outcome by operator and the labels of the operands.</summary>
  private static readonly Lazy<IReadOnlyDictionary<(string Op, string Left, string Right), string>> _recording = new(() => File.ReadLines(Path.Combine(Fixture, "golden", "operators.golden"))
    .Where(line => line.Length > 0)
    .Select(line => line.Split('\t'))
    .ToDictionary(fields => (fields[0], fields[1], fields[2]), fields => fields[3]));

  /// <summary>Whether <c>record.py</c> records a pair: not <c>is</c> of two immutable values, nor a wide <c>int</c> to a huge power.</summary>
  private static bool Recorded(Operator op, Sample a, Sample? b)
    => !(op.Name == "is" && a.Immutable && b!.Immutable) && !(op.Name == "**" && a.Wide && b!.Huge);

  /// <summary>What a driver gives, or the exception it raises as CPython's recording writes it: <c>E:class:message</c>.</summary>
  private static (string Outcome, IrVariantTag? Tag) Outcome(int index, object[] arguments) {
    string shown;
    try {
      shown = (string)IrInterpreter.Call(_module.Value, $"Op{index}", arguments)!;
    } catch (IrException exception) {
      return ($"E:{Classes.PythonName(exception.Class)}:{exception.Message}", null);
    }

    var bar = shown.IndexOf('|', StringComparison.Ordinal);
    return (shown[(bar + 1)..], (IrVariantTag)int.Parse(shown[..bar], CultureInfo.InvariantCulture));
  }

  /// <summary>Whether two floats as their reprs are at most one unit in the last place apart.</summary>
  private static bool WithinAnUlp(string actual, string expected) {
    static double? Value(string outcome) => outcome.StartsWith("float:", StringComparison.Ordinal) && double.TryParse(outcome[6..], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
    return Value(actual) is { } a && Value(expected) is { } e && !double.IsNaN(a) && Math.Abs(BitConverter.DoubleToInt64Bits(a) - BitConverter.DoubleToInt64Bits(e)) <= 1;
  }

  /// <summary>Whether an outcome is what CPython recorded: equal, an error of the same class (a <c>TypeError</c> or a <c>ZeroDivisionError</c> with its message), or one of the two documented differences.</summary>
  private static bool Agrees(Operator op, string actual, string expected) {
    if (actual == expected)
      return true;
    if (expected.StartsWith("E:", StringComparison.Ordinal) && !expected.StartsWith("E:TypeError:", StringComparison.Ordinal) && !expected.StartsWith("E:ZeroDivisionError:", StringComparison.Ordinal))
      return actual.StartsWith(expected[..(expected.IndexOf(':', 2) + 1)], StringComparison.Ordinal);
    if (expected.StartsWith("complex:", StringComparison.Ordinal))
      return actual.StartsWith("E:ArithmeticError:", StringComparison.Ordinal);
    return op.Name == "**" && WithinAnUlp(actual, expected);
  }

  private static string Name(string op) => op switch {
    "+" => "Plus",
    "-" => "Minus",
    "*" => "Times",
    "/" => "Divide",
    "//" => "FloorDivide",
    "%" => "Remainder",
    "**" => "Power",
    "&" => "BitAnd",
    "|" => "BitOr",
    "^" => "BitXor",
    "==" => "Equal",
    "!=" => "NotEqual",
    "<" => "Less",
    "<=" => "LessOrEqual",
    ">" => "Greater",
    ">=" => "GreaterOrEqual",
    "is" => "Is",
    "~" => "Invert",
    _ => op
  };

  private static IEnumerable<TestCaseData> Operators() => _operators.Select(op => new TestCaseData(op.Name).SetName($"Operator_{Name(op.Name)}_IsWhatCPythonComputes"));

  #endregion

  /// <summary>
  /// Every pair of samples gives what CPython gave, with only the documented differences; every failure
  /// is one the table's trap states, a <c>TypeError</c> as its <c>TypeError</c>, and every result is of
  /// the element the table's result says.
  /// </summary>
  [TestCaseSource(nameof(Operators)), Category("Slow")]
  public void EveryPair_IsWhatCPythonComputes(string name) {
    var index = Array.FindIndex(_operators, op => op.Name == name);
    var op = _operators[index];
    var domain = new DynamicFacts(Table.Joins);
    var compared = 0;
    for (var i = 0; i < _samples.Length; ++i)
      for (var j = 0; j < (op.Binary ? _samples.Length : 1); ++j) {
        var (a, b) = (_samples[i], op.Binary ? _samples[j] : null);
        if (!Recorded(op, a, b))
          continue;

        var expected = _recording.Value[(op.Name, a.Label, b?.Label ?? "-")];
        var (actual, tag) = Outcome(index, op.Binary ? [i, j] : [i]);
        var what = $"{a.Name} {op.Name} {b?.Name}";
        Assert.That(Agrees(op, actual, expected), Is.True, $"{what}: CPython gives {expected}, the helpers {actual}");
        ++compared;
        if (op.Operation is not { } operation)
          continue;

        var right = b?.Element ?? DynamicType.Nothing;
        if (tag is { } produced)
          Assert.That(domain.Contains(DynamicFact.Proven(Table.Result(operation, a.Element, right)), new IrVariant(produced, null)), Is.True,
            $"{what} = {actual}, the table says {Table.Result(operation, a.Element, right)}");
        else
          Assert.That(Table.Trap(operation, a.Element, right), actual.StartsWith("E:TypeError:", StringComparison.Ordinal) ? Is.EqualTo(PySemantics.TypeError) : Has.Property(nameof(DynamicTrap.MayFail)).True,
            $"{what} raises {actual}, which the table must state");
      }

    Assert.That(compared, Is.GreaterThan(_samples.Length / 2));
  }

  /// <summary>
  /// The recording is what the CPython of the toolchain gives today: <c>record.py</c> runs again under
  /// the interpreter <c>POLYPILER_PYTHON</c> names, else <c>python3</c>, and prints the sealed file
  /// line for line. Only an interpreter of the series the toolchain lock pins can, as the messages of
  /// one series differ from another's (3.13 says <c>float division by zero</c>, 3.14 <c>division by zero</c>);
  /// on a host of another the test is inconclusive.
  /// </summary>
  [Test, Category("EndToEnd")]
  public void TheRecording_IsWhatCPythonPrintsToday() {
    var series = RunPython("-c", "import sys; print('%d.%d' % sys.version_info[:2])").Trim();
    if (series != RecordedSeries)
      Assert.Inconclusive($"the recording is CPython {RecordedSeries}'s and this host runs {series}; POLYPILER_PYTHON names an interpreter of {RecordedSeries}");

    var printed = RunPython(Path.Combine(Fixture, "record.py")).ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
    var sealedLines = File.ReadLines(Path.Combine(Fixture, "golden", "operators.golden")).Where(line => line.Length > 0).ToArray();
    Assert.That(printed, Is.EqualTo(sealedLines));
  }

  /// <summary>The series of CPython the recording comes from, the one <c>tooling/toolchains.lock</c> pins.</summary>
  private const string RecordedSeries = "3.14";

  /// <summary>What the oracle's interpreter prints, run isolated on the arguments.</summary>
  private static string RunPython(params string[] arguments) {
    var start = new ProcessStartInfo(PythonOracle.Interpreter) {
      RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, StandardOutputEncoding = Encoding.UTF8
    };
    foreach (var argument in new[] { "-I", "-B" }.Concat(arguments))
      start.ArgumentList.Add(argument);

    using var process = Process.Start(start)!;
    var errors = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, errors.Result);
    return output;
  }

  [Test]
  public void TheRecording_HasEveryCase_AndNoOther() {
    var recorded = _samples.Take(_recorded).ToArray();
    var cases = _operators.SelectMany(op => recorded.SelectMany(a => op.Binary
      ? recorded.Where(b => Recorded(op, a, b)).Select(b => (op.Name, a.Label, b.Label))
      : [(op.Name, a.Label, "-")])).ToHashSet();
    Assert.That(_recording.Value.Keys.ToHashSet().SetEquals(cases), Is.True, "the samples and operators of record.py are this test's");
  }

  [Test]
  public void TheHelpers_PassTheVerifier_AndCallOnlyHelpers() {
    Assert.That(IrVerifier.Verify(_module.Value), Is.Empty);
    foreach (var helper in PyHelpers.All.Values) {
      Assert.That(helper.Name, Does.StartWith(PyHelpers.Prefix).Or.StartWith("Py"));
      Assert.That(IrTree.Nodes(helper.Body).OfType<IrCall>().Select(call => call.Function), Has.All.Matches<string>(PyHelpers.IsHelper), helper.Name);
    }
  }

  [Test]
  public void Closure_TakesEveryHelperCalled_AndIgnoresOtherNames() {
    var add = PyHelpers.Closure([PyHelpers.Add]);
    Assert.That(add.Select(function => function.Name), Does.Contain(PyHelpers.Add).And.Contain(PyHelpers.Kind).And.Contain(PyHelpers.MakeTuple).And.Contain(PyHelpers.TupleName + ".__init__"));
    Assert.That(PyHelpers.Types(add), Is.EqualTo(new[] { PyHelpers.TupleClass }));
    var truthy = PyHelpers.Closure([PyHelpers.Truthy]);
    Assert.That(truthy.Select(function => function.Name), Does.Not.Contain(PyHelpers.Add));
    var dividing = PyHelpers.Closure([PyHelpers.TrueDivide]);
    Assert.That(dividing.Select(function => function.Name), Does.Contain("PyTrueDivideInt").And.Contain(PyHelpers.TupleName + ".__init__"), "the kind of an operand tests for a tuple");
    var raising = PyHelpers.Closure(["PyTrueDivideInt"]);
    Assert.That(raising.Select(function => function.Name), Does.Not.Contain(PyHelpers.TupleName + ".__init__"), "raising an exception makes no tuple");
    Assert.That(PyHelpers.Types(raising), Is.Empty);
    Assert.That(PyHelpers.Closure(["Main", "PlyVarArith"]), Is.Empty);
    Assert.That(PyHelpers.Types([]), Is.Empty);
    Assert.That(() => PyHelpers.Closure(null!), Throws.ArgumentNullException);
    Assert.That(() => PyHelpers.Types(null!), Throws.ArgumentNullException);
    Assert.That(PyHelpers.Constants(PyHelpers.Closure([PyHelpers.Repr])), Is.EqualTo(new[] { PyHelpers.NonPrintable }));
    Assert.That(PyHelpers.Constants(add), Is.Empty);
    Assert.That(PyHelpers.Types(PyHelpers.Closure([PyHelpers.Repr])), Is.EqualTo(new[] { PyHelpers.TupleClass }), "a helper that only tests for a tuple names its class");
    Assert.That(() => PyHelpers.Constants(null!), Throws.ArgumentNullException);
    Assert.That(() => PyHelpers.IsHelper(null!), Throws.ArgumentNullException);
  }


  /// <summary>
  /// Calls one helper on two values of the cases' small language, the second the very object of the
  /// first where both are written alike, and gives the result's repr - the text itself for
  /// <see cref="PyHelpers.Repr"/> - or the exception as the recording writes it.
  /// </summary>
  private static string Run(string helper, IrType type, int? code, string left, string? right) {
    var (x, y) = (new IrLocal("x", IrType.Variant), new IrLocal("y", IrType.Variant));
    IrExpr[] arguments = [.. code is { } value ? [I(value)] : Array.Empty<IrExpr>(), new IrLocalRef(x), .. right is null ? [] : new IrExpr[] { new IrLocalRef(y) }];
    var call = new IrCall(helper, type, arguments);
    var shown = helper == PyHelpers.Repr ? (IrExpr)call : new IrCall(PyHelpers.Repr, IrType.String, [BoxOf(call)]);
    var module = new IrModule("One", [
      .. PyHelpers.All.Values,
      UnionCases.BoxConstructor(),
      new IrFunction("F", true, IrType.String, [], [x, y], new IrBlock([
        new IrDeclare(x, Value(left)),
        new IrDeclare(y, right is null ? None : right == left ? new IrLocalRef(x) : Value(right)),
        new IrReturn(shown)
      ]))
    ], PyHelpers.Constants(PyHelpers.All.Values)) { Types = [PyHelpers.TupleClass, UnionCases.Box] };
    try {
      return (string)IrInterpreter.Call(module, "F", [])!;
    } catch (IrException exception) {
      return $"E:{Classes.PythonName(exception.Class)}:{exception.Message}";
    }
  }

  /// <summary>
  /// The scenarios of #1594 and the boundaries of the helpers no sample reaches, with CPython's outcome:
  /// <c>int + str</c> traps with CPython's message, a <c>bool</c> is an <c>int</c>, the edges of the repr
  /// of a float, of an int and of a str, of an index-sized count, of <c>int()</c> and <c>float()</c> of a
  /// str and of the formatting of <c>str % x</c>. The cases marked as the translation's own are its
  /// documented outcomes where CPython names an address or implements more: the text of a function and a
  /// format conversion of no <c>%s %r %d %i</c>.
  /// </summary>
  [TestCase("add", "'1'", "1", "E:TypeError:can only concatenate str (not \"int\") to str")]
  [TestCase("add", "True", "1", "2")]
  [TestCase("repr", "1e-04", null, "0.0001")]
  [TestCase("repr", "1e15", null, "1000000000000000.0")]
  [TestCase("repr", "123456789012345678.0", null, "1.2345678901234568e+17")]
  [TestCase("repr", "1e-300", null, "1e-300")]
  [TestCase("repr", "0.1", null, "0.1")]
  [TestCase("repr", "-123.456", null, "-123.456")]
  [TestCase("repr", "2**100", null, "1267650600228229401496703205376")]
  [TestCase("repr", "-10**18", null, "-1000000000000000000")]
  [TestCase("repr", @"'a\\b\n\x01\x7f\xad""'", null, @"'a\\b\n\x01\x7f\xad""'")]
  [TestCase("repr", @"'\'""'", null, @"'\'""'")]
  [TestCase("repr", @"""it's""", null, @"""it's""")]
  [TestCase("repr", @"'\r\t\xe9'", null, "'\\r\\té'")]
  [TestCase("mul", "'ab'", "2**63-1", "E:OverflowError")]
  [TestCase("mul", "'ab'", "2**63", "E:OverflowError:cannot fit 'int' into an index-sized integer")]
  [TestCase("mul", "'ab'", "-2**63", "''")]
  [TestCase("mul", "''", "2**62", "''")]
  [TestCase("mul", "[1]", "2", "[1, 1]")]
  [TestCase("mul", "(1,)", "-1", "()")]
  [TestCase("mod", "'%d%%'", "1.9", "'1%'")]
  [TestCase("mod", "'%d'", "True", "'1'")]
  [TestCase("mod", "'%i'", "'a'", "E:TypeError:%i format: a real number is required, not str")]
  [TestCase("mod", "'%r'", "'a'", "\"'a'\"")]
  [TestCase("mod", "'%s %s'", "(1, 'a')", "'1 a'")]
  [TestCase("mod", "'%'", "1", "E:ValueError")]
  [TestCase("mod", "'%f'", "1", "E:RuntimeError")]
  [TestCase("mod", "'a'", "{}", "'a'")]
  [TestCase("int", "' -1_000 '", null, "-1000")]
  [TestCase("int", "'+7'", null, "7")]
  [TestCase("int", "'1__0'", null, "E:ValueError")]
  [TestCase("int", "'_1'", null, "E:ValueError")]
  [TestCase("int", "'1_'", null, "E:ValueError")]
  [TestCase("int", "'-'", null, "E:ValueError")]
  [TestCase("float", "' -Infinity '", null, "-inf")]
  [TestCase("float", "'NaN'", null, "nan")]
  [TestCase("float", "'1_0.2_5e-1_0'", null, "1.025e-09")]
  [TestCase("float", "'.5'", null, "0.5")]
  [TestCase("float", "'5.'", null, "5.0")]
  [TestCase("float", "'1e'", null, "E:ValueError")]
  [TestCase("float", "'1e+'", null, "E:ValueError")]
  [TestCase("float", "'.'", null, "E:ValueError")]
  [TestCase("float", "'1._5'", null, "E:ValueError")]
  [TestCase("float", "'1x'", null, "E:ValueError")]
  [TestCase("float", "2**1024", null, "E:OverflowError")]
  [TestCase("truthy", "{}", null, "False")]
  [TestCase("truthy", "f", null, "True")]
  [TestCase("str", "f", null, "'<function object>'")]
  [TestCase("eq", "f", "f", "False")]
  [TestCase("eq", "o", "o", "True")]
  [TestCase("eq", "o", "p", "False")]
  [TestCase("is", "o", "o", "True")]
  [TestCase("is", "[1]", "[1]", "True")]
  [TestCase("is", "f", "f", "False")]
  [TestCase("is", "1.5", "1.5", "True")]
  [TestCase("is", "'a'", "'a'", "True")]
  [TestCase("lt", "[1, 2]", "[1]", "False")]
  [TestCase("lt", "(1,)", "(1, 'a')", "True")]
  [TestCase("lt", "[1]", "['a']", "E:TypeError:'<' not supported between instances of 'int' and 'str'")]
  [TestCase("eq", "[1, [2]]", "[1, [2]]", "True")]
  [TestCase("eq", "2**64", "1.8446744073709552e+19", "True")]
  [TestCase("eq", "1.5", "True", "False")]
  [TestCase("lt", "1.5", "2", "True")]
  [TestCase("pow", "2", "-1", "0.5")]
  [TestCase("pos", "-2.5", null, "-2.5")]
  public void Helper_GivesWhatCPythonGives(string helper, string left, string? right, string expected) {
    var (name, type, code) = helper switch {
      "add" => (PyHelpers.Add, IrType.Variant, (int?)null),
      "mul" => (PyHelpers.Multiply, IrType.Variant, null),
      "mod" => (PyHelpers.Modulo, IrType.Variant, null),
      "pow" => (PyHelpers.Power, IrType.Variant, null),
      "pos" => (PyHelpers.Positive, IrType.Variant, null),
      "repr" => (PyHelpers.Repr, IrType.String, null),
      "int" => (PyHelpers.ToInt, IrType.BigInt, null),
      "float" => (PyHelpers.ToFloat, IrType.F64, null),
      "truthy" => (PyHelpers.Truthy, IrType.Bool, null),
      "str" => (PyHelpers.Str, IrType.String, null),
      "eq" => (PyHelpers.Eq, IrType.Bool, null),
      "is" => (PyHelpers.Is, IrType.Bool, null),
      _ => (PyHelpers.Compare, IrType.Bool, 0)
    };
    var actual = Run(name, type, code, left, right);
    if (expected.StartsWith("E:", StringComparison.Ordinal) && expected.IndexOf(':', 2) < 0)
      Assert.That(actual, Does.StartWith(expected + ":"));
    else
      Assert.That(actual, Is.EqualTo(expected));
  }

  /// <summary>The value a test case names: a literal of the cases' small language, <c>{}</c> a dict, <c>f</c> a function, <c>o</c> an object and <c>p</c> no object.</summary>
  private static IrExpr Value(string text) {
    switch (text) {
      case "True" or "False":
        return Of(IrVariantTag.Bool, new IrConst(IrType.Bool, text == "True" ? 1 : 0));
      case "{}":
        return Of(IrVariantTag.Map, new IrCollection(IrCollectionOp.MapNew, IrVariants.PayloadType(IrVariantTag.Map)!, []));
      case "f":
        return Of(IrVariantTag.Function, new IrFunctionRef(IrVariants.PayloadType(IrVariantTag.Function)!, "F"));
      case "o":
        return Of(IrVariantTag.Object, new IrNew(IrType.Object(UnionCases.Box), UnionCases.Box.Constructors[0], []));
      case "p":
        return Of(IrVariantTag.Object, new IrNull(IrVariants.RootObjectType));
    }

    if (text[0] is '[' or '(')
      return Sequence(text);
    if (text[0] is '\'' or '"')
      return Text(Regex.Unescape(text[1..^1]));
    if (text.Contains("**", StringComparison.Ordinal)) {
      var (sign, body) = text.StartsWith('-') ? (-1, text[1..]) : (1, text);
      var parts = body.Split("**");
      var exponent = parts[1].Split('-');
      var power = BigInteger.Pow(int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(exponent[0], CultureInfo.InvariantCulture));
      return Int((sign * power) - (exponent.Length > 1 ? 1 : 0));
    }

    return text.Contains('.') || text.Contains('e')
      ? Float(double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture))
      : Int(BigInteger.Parse(text, CultureInfo.InvariantCulture));
  }

  /// <summary>A list or a tuple of the cases' literals, nested ones among them.</summary>
  private static IrExpr Sequence(string text) {
    var inner = text[1..^1];
    var elements = new List<IrExpr>();
    var (depth, start) = (0, 0);
    for (var i = 0; i <= inner.Length; ++i) {
      if (i < inner.Length && inner[i] is '[' or '(')
        ++depth;
      else if (i < inner.Length && inner[i] is ']' or ')')
        --depth;
      else if (i == inner.Length || (inner[i] == ',' && depth == 0)) {
        if (inner[start..i].Trim().Length > 0)
          elements.Add(Value(inner[start..i].Trim()));
        start = i + 1;
      }
    }

    return text[0] == '[' ? List([.. elements]) : Tuple([.. elements]);
  }

  #region The table

  private static readonly DynamicType _bool = E(IrType.Bool);
  private static readonly DynamicType _none = DynamicType.Optional(DynamicType.Nothing, DynamicMissing.Null);
  private static readonly DynamicType _other = DynamicType.OfTag(IrVariantTag.Map);

  [Test]
  public void Result_OfTheScenarios_IsTheirElement() {
    Assert.That(Table.Result(DynamicOperation.Add, _int, E(IrType.I32)), Is.EqualTo(_int), "every integer is an int");
    Assert.That(Table.Result(DynamicOperation.Add, _bool, _bool), Is.EqualTo(_int), "a bool is an int");
    Assert.That(Table.Result(DynamicOperation.Add, _int, _float), Is.EqualTo(_float));
    Assert.That(Table.Result(DynamicOperation.Add, _int, _str), Is.EqualTo(DynamicType.Nothing), "int + str always raises");
    Assert.That(Table.Result(DynamicOperation.Add, _str, _str), Is.EqualTo(_str));
    Assert.That(Table.Result(DynamicOperation.Multiply, _list, _bool), Is.EqualTo(_list));
    Assert.That(Table.Result(DynamicOperation.Multiply, _int, _tuple), Is.EqualTo(_tuple));
    Assert.That(Table.Result(DynamicOperation.Modulo, _str, _other), Is.EqualTo(_str));
    Assert.That(Table.Result(DynamicOperation.Power, _int, _int), Is.EqualTo(DynamicType.Union(Table.Joins, _int, _float)), "a negative exponent makes a float");
    Assert.That(Table.Result(DynamicOperation.Divide, _int, _int), Is.EqualTo(_float));
    Assert.That(Table.Result(DynamicOperation.And, _bool, _bool), Is.EqualTo(_bool));
    Assert.That(Table.Result(DynamicOperation.Xor, _bool, _int), Is.EqualTo(_int));
    Assert.That(Table.Result(DynamicOperation.Negate, _bool, DynamicType.Nothing), Is.EqualTo(_int));
    Assert.That(Table.Result(DynamicOperation.Negate, _float, DynamicType.Nothing), Is.EqualTo(_float));
    Assert.That(Table.Result(DynamicOperation.Not, _float, DynamicType.Nothing), Is.EqualTo(DynamicType.Nothing));
    Assert.That(Table.Result(DynamicOperation.Add, DynamicType.Optional(_int, DynamicMissing.Null), _int), Is.EqualTo(_int), "None + int raises");
    Assert.That(Table.Result(DynamicOperation.Add, _other, _int), Is.EqualTo(DynamicType.Variant));
    Assert.That(Table.Result(DynamicOperation.Add, DynamicType.Variant, _int), Is.EqualTo(DynamicType.Variant));
    Assert.That(Table.Result(DynamicOperation.Less, _other, _int), Is.EqualTo(_bool));
    Assert.That(Table.Result(DynamicOperation.ToNumber, _str, DynamicType.Nothing), Is.EqualTo(_float));
    Assert.That(Table.Result(DynamicOperation.ToString, _list, DynamicType.Nothing), Is.EqualTo(_str));
    Assert.That(Table.Result(DynamicOperation.Index, _list, _int), Is.EqualTo(DynamicType.Variant));
    Assert.That(() => Table.Result(DynamicOperation.Add, null!, _int), Throws.ArgumentNullException);
    Assert.That(() => Table.Result(DynamicOperation.Add, _int, null!), Throws.ArgumentNullException);
  }

  [Test]
  public void Kinds_OfEveryElement_AndTheirElementsBack() {
    var root = DynamicType.OfTag(IrVariantTag.Object);
    Assert.That(Table.Result(DynamicOperation.Add, root, root), Is.EqualTo(DynamicType.Variant), "an object may be no tuple");
    Assert.That(Table.Result(DynamicOperation.Add, DynamicType.Nominal(PyHelpers.TupleClass), _tuple), Is.EqualTo(_tuple));
    Assert.That(Table.Result(DynamicOperation.Add, DynamicType.Nominal(UnionCases.Box), _int), Is.EqualTo(DynamicType.Variant));
    Assert.That(Table.Result(DynamicOperation.Add, E(IrType.Object(UnionCases.Box)), _int), Is.EqualTo(DynamicType.Variant));
    Assert.That(Table.Result(DynamicOperation.Add, E(IrType.F32), _int), Is.EqualTo(DynamicType.Variant), "a binary32 is no Python value");
    Assert.That(Table.Result(DynamicOperation.Add, DynamicType.Optional(_int, DynamicMissing.Empty), _int), Is.EqualTo(DynamicType.Variant));
    Assert.That(Table.Result(DynamicOperation.Add, DynamicType.Union(Table.Joins, _int, _str), _str), Is.EqualTo(_str));
    Assert.That(Table.Result(DynamicOperation.Add, DynamicType.Union(Table.Joins, _int, _float), _int), Is.EqualTo(DynamicType.Union(Table.Joins, _int, _float)));
    Assert.That(Table.Result(DynamicOperation.Add, _none, _none), Is.EqualTo(DynamicType.Nothing));
    Assert.That(Table.Joins.Join(IrType.I32, IrType.BigInt), Is.EqualTo(IrType.BigInt));
    Assert.That(Table.Joins.Join(IrType.Bool, IrType.BigInt), Is.Null, "type() tells a bool from an int");
    Assert.That(Table.Joins.Join(IrType.F64, IrType.BigInt), Is.Null);
  }

  [Test]
  public void Trap_OfEveryOperation_IsWhatTheHelpersRaise() {
    Assert.That(Table.Trap(DynamicOperation.Equal, _other, _int), Is.EqualTo(DynamicTrap.None));
    Assert.That(Table.Trap(DynamicOperation.Truthiness, _other, DynamicType.Nothing), Is.EqualTo(DynamicTrap.None));
    Assert.That(Table.Trap(DynamicOperation.ToNumber, _list, DynamicType.Nothing), Is.EqualTo(PySemantics.TypeError));
    Assert.That(Table.Trap(DynamicOperation.ToNumber, _str, DynamicType.Nothing), Is.EqualTo(PySemantics.ValueError));
    Assert.That(Table.Trap(DynamicOperation.ToNumber, _int, DynamicType.Nothing), Is.EqualTo(PySemantics.OverflowError));
    Assert.That(Table.Trap(DynamicOperation.ToNumber, _float, DynamicType.Nothing), Is.EqualTo(DynamicTrap.None));
    Assert.That(Table.Trap(DynamicOperation.Less, _int, _float), Is.EqualTo(DynamicTrap.None));
    Assert.That(Table.Trap(DynamicOperation.Less, _str, _str), Is.EqualTo(DynamicTrap.None));
    Assert.That(Table.Trap(DynamicOperation.Less, _list, _list), Is.EqualTo(PySemantics.TypeError), "their items may be unordered");
    Assert.That(Table.Trap(DynamicOperation.Less, _int, _str), Is.EqualTo(PySemantics.TypeError));
    Assert.That(Table.Trap(DynamicOperation.Add, _int, _int), Is.EqualTo(DynamicTrap.None));
    Assert.That(Table.Trap(DynamicOperation.Add, _int, _float), Is.EqualTo(PySemantics.OverflowError));
    Assert.That(Table.Trap(DynamicOperation.Multiply, _str, _int), Is.EqualTo(PySemantics.OverflowError));
    Assert.That(Table.Trap(DynamicOperation.Add, _int, _str), Is.EqualTo(PySemantics.TypeError));
    Assert.That(Table.Trap(DynamicOperation.Add, _other, _int), Is.EqualTo(PySemantics.TypeError));
    Assert.That(Table.Trap(DynamicOperation.Modulo, _str, _int), Is.EqualTo(PySemantics.TypeError));
    Assert.That(Table.Trap(DynamicOperation.Divide, _int, _int), Is.EqualTo(PySemantics.ZeroDivisionError));
    Assert.That(Table.Trap(DynamicOperation.Negate, _float, DynamicType.Nothing), Is.EqualTo(DynamicTrap.None));
    Assert.That(Table.Trap(DynamicOperation.Not, _float, DynamicType.Nothing), Is.EqualTo(PySemantics.TypeError));
    Assert.That(Table.Trap(DynamicOperation.Call, _other, DynamicType.Nothing), Is.EqualTo(PySemantics.TypeError));
    Assert.That(() => Table.Trap(DynamicOperation.Add, null!, _int), Throws.ArgumentNullException);
    Assert.That(() => Table.Trap(DynamicOperation.Add, _int, null!), Throws.ArgumentNullException);
  }

  /// <summary>The kinds of operand the typed expansions cover, with values of each.</summary>
  private static readonly Dictionary<string, (IrType Type, object[] Values)> _kinds = new() {
    ["bigint"] = (IrType.BigInt, [BigInteger.Zero, BigInteger.One, new BigInteger(-7), BigInteger.Pow(2, 64)]),
    ["i32"] = (IrType.I32, [0, 3, -1, int.MinValue]),
    ["f64"] = (IrType.F64, [0.0, -0.0, 1.5, double.NaN, double.PositiveInfinity]),
    ["str"] = (IrType.String, ["", "a", "ab"]),
    ["bool"] = (IrType.Bool, [true, false])
  };

  private static IEnumerable<TestCaseData> Expansions() {
    foreach (var op in _operators.Where(op => op.Operation is not null))
      foreach (var left in _kinds.Keys)
        foreach (var right in op.Binary ? [.. _kinds.Keys] : new[] { "-" })
          yield return new TestCaseData(op.Name, left, right).SetName($"Expand_{Name(op.Name)}_{left}_{right}");
  }

  /// <summary>Typed operands given in variants: the table's expansion on the typed values computes what the helper computes, wherever the table has one.</summary>
  [TestCaseSource(nameof(Expansions))]
  public void Expansion_ComputesWhatTheHelperComputes(string name, string leftKind, string rightKind) {
    var op = _operators.First(candidate => candidate.Name == name && candidate.Operation is not null);
    var operation = op.Operation!.Value;
    var (leftType, leftValues) = _kinds[leftKind];
    var a = new IrLocal("a", leftType);
    IrLocal? b = op.Binary ? new IrLocal("b", _kinds[rightKind].Type) : null;
    var (leftElement, rightElement) = (E(leftType), b is null ? DynamicType.Nothing : E(b.Type));
    var expanded = Table.Expand(operation, new IrLocalRef(a), leftElement, b is null ? null : new IrLocalRef(b), rightElement);
    if (expanded is null)
      return;

    Assert.That(expanded.Type, Is.EqualTo(Table.Result(operation, leftElement, rightElement).ToIrType()));
    IrLocal[] parameters = b is null ? [a] : [a, b];
    IrExpr Box(IrLocal local) => Of(IrVariants.TagOf(local.Type)!.Value, new IrLocalRef(local));
    var helper = new IrCall(op.Helper, op.Type, [.. op.Code is { } code ? [I(code)] : Array.Empty<IrExpr>(), .. parameters.Select(Box)]);
    var module = new IrModule("Expansion", [
      .. PyHelpers.All.Values,
      new IrFunction("Helper", true, IrType.String, parameters, [], new IrBlock([new IrReturn(new IrCall(PyHelpers.Repr, IrType.String, [BoxOf(helper)]))])),
      new IrFunction("Typed", true, IrType.String, parameters, [], new IrBlock([new IrReturn(new IrCall(PyHelpers.Repr, IrType.String, [BoxOf(expanded)]))]))
    ], PyHelpers.Constants(PyHelpers.All.Values)) { Types = [PyHelpers.TupleClass] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    foreach (var x in leftValues)
      foreach (var y in b is null ? new object?[] { null } : _kinds[rightKind].Values) {
        object[] arguments = b is null ? [x] : [x, y!];
        Assert.That(IrInterpreter.Call(module, "Typed", arguments), Is.EqualTo(IrInterpreter.Call(module, "Helper", arguments)), $"{x} {name} {y}");
      }
  }

  [Test]
  public void Expand_WithoutAnExactResult_KeepsTheHelper() {
    var a = new IrLocalRef(new IrLocal("a", IrType.Variant));
    Assert.That(Table.Expand(DynamicOperation.Add, a, DynamicType.Variant, a, _int), Is.Null);
    Assert.That(Table.Expand(DynamicOperation.Divide, a, _float, a, _float), Is.Null, "a division keeps its ZeroDivisionError in the helper");
    Assert.That(() => Table.Expand(DynamicOperation.Add, null!, _int, a, _int), Throws.ArgumentNullException);
    Assert.That(() => Table.Expand(DynamicOperation.Add, a, null!, a, _int), Throws.ArgumentNullException);
    Assert.That(() => Table.Expand(DynamicOperation.Add, a, _int, a, null!), Throws.ArgumentNullException);
  }

  [Test]
  public void Classify_NamesEveryHelperOfAnOperation_AndNoOtherExpression() {
    var (a, b) = ((IrExpr)new IrLocalRef(new IrLocal("a", IrType.Variant)), (IrExpr)new IrLocalRef(new IrLocal("b", IrType.Variant)));
    foreach (var op in _operators.Where(op => op.Operation is not null)) {
      var call = new IrCall(op.Helper, op.Type, [.. op.Code is { } code ? [I(code)] : Array.Empty<IrExpr>(), a, .. op.Binary ? [b] : Array.Empty<IrExpr>()]);
      Assert.That(Table.Classify(call), Is.EqualTo(new DynamicCall(op.Operation!.Value, a, op.Binary ? b : null)), op.Name);
    }

    Assert.That(Table.Classify(new IrCall(PyHelpers.Compare, IrType.Bool, [I(4), a, b])), Is.EqualTo(new DynamicCall(DynamicOperation.Equal, a, b)));
    Assert.That(Table.Classify(new IrCall(PyHelpers.Compare, IrType.Bool, [I(6), a, b])), Is.Null);
    Assert.That(Table.Classify(new IrCall(PyHelpers.Bits, IrType.Variant, [I(3), a, b])), Is.Null);
    Assert.That(Table.Classify(new IrCall(PyHelpers.Positive, IrType.Variant, [a])), Is.Null);
    Assert.That(Table.Classify(new IrCall(PyHelpers.Add, IrType.Variant, [a])), Is.Null);
    Assert.That(Table.Classify(a), Is.Null);
    Assert.That(() => Table.Classify(null!), Throws.ArgumentNullException);
  }

  [Test]
  public void IsHelper_AndName_SpeakPython() {
    Assert.That(Table.IsHelper(PyHelpers.Add), Is.True);
    Assert.That(Table.IsHelper("PyFloorDivideInt"), Is.True, "the functions of Python's numbers the helpers call");
    Assert.That(Table.IsHelper("Main"), Is.False);
    string[] names = ["bool", "int", "int", "float", "str", "list", "tuple", "Box"];
    DynamicExact[] elements = [(DynamicExact)_bool, (DynamicExact)_int, (DynamicExact)E(IrType.I32), (DynamicExact)_float, (DynamicExact)_str, (DynamicExact)_list, (DynamicExact)_tuple, (DynamicExact)E(IrType.Object(UnionCases.Box))];
    Assert.That(elements.Select(Table.Name), Is.EqualTo(names));
    Assert.That(() => Table.Name(null!), Throws.ArgumentNullException);
  }

  #endregion

}
