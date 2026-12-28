using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>The white space the trims take off (#3388) and the literals of NaN and the infinities (#3389) in VBScript.</summary>
[TestFixture]
public sealed class VBScriptTrimAndNaNTests {

  /// <summary>WhiteSpace and LineTerminator of ECMA-262, sections 12.2 and 12.3, with the space separators of Unicode.</summary>
  private static readonly int[] _ecma = [
    0x9, 0xA, 0xB, 0xC, 0xD, 0x20, 0xA0, 0x1680, 0x2000, 0x2001, 0x2002, 0x2003, 0x2004, 0x2005, 0x2006, 0x2007, 0x2008, 0x2009, 0x200A,
    0x2028, 0x2029, 0x202F, 0x205F, 0x3000, 0xFEFF
  ];

  private static IrFunction Trims(string name, IrIntrinsicOp op, WhitespaceSet set) {
    var text = L("s", IrType.String);
    return Function(name, IrType.String, [text], new IrReturn(new IrIntrinsic(op, IrType.String, [R(text), StringOperations.Set(set)])));
  }

  private static IrModule Trims() => new("M", [
    Trims("N", IrIntrinsicOp.StrTrim, WhitespaceSet.DotNet), Trims("NS", IrIntrinsicOp.StrTrimStart, WhitespaceSet.DotNet), Trims("NE", IrIntrinsicOp.StrTrimEnd, WhitespaceSet.DotNet),
    Trims("E", IrIntrinsicOp.StrTrim, WhitespaceSet.Ecma), Trims("ES", IrIntrinsicOp.StrTrimStart, WhitespaceSet.Ecma), Trims("EE", IrIntrinsicOp.StrTrimEnd, WhitespaceSet.Ecma)
  ]);

  private static string Joined(IEnumerable<int> units) => string.Join(' ', units.Select(unit => unit.ToString(CultureInfo.InvariantCulture)));

  [Test]
  [Category("EndToEnd")]
  public void EveryCodeUnit_IsTrimmedByTheSetThatHoldsIt() {
    const string Sweep = """
      Dim test_c, test_n, test_e
      For test_c = 0 To 65535
        If N(ChrW(test_c)) = "" Then test_n = test_n & " " & test_c
        If E(ChrW(test_c)) = "" Then test_e = test_e & " " & test_c
      Next
      WScript.Echo Mid(test_n, 2)
      WScript.Echo Mid(test_e, 2)
      """;
    var dotnet = Enumerable.Range(0, 0x10000).Where(unit => char.IsWhiteSpace((char)unit));
    Assert.That(RunLines(Emit(Trims()), Sweep), Is.EqualTo(new[] { Joined(dotnet), Joined(_ecma) }));
  }

  [Test]
  [Category("EndToEnd")]
  public void EachTrim_CutsItsOwnEnds() {
    string[] texts = ["", " ", "a", " a b ", "\u0085a\u0085", "\uFEFFa\uFEFF", "\u3000\u2028\ta\u1680\u2029\n", "\u200Ba\u200B", "\u2003\u0085\uFEFF"];
    var module = Trims();
    var calls = module.Functions.SelectMany(function => texts.Select(text => (function.Name, Text: text))).ToArray();
    const string Units = """
      Function test_units(ByVal s)
        Dim i
        test_units = "<"
        For i = 1 To Len(s)
          test_units = test_units & (AscW(Mid(s, i, 1)) And &HFFFF&) & ","
        Next
      End Function
      """;
    static string Script(string text) => "\"\"" + string.Concat(text.Select(unit => $" & ChrW({(int)unit})"));
    var lines = RunLines(Emit(module), Units + "\n" + string.Join('\n', calls.Select(call => $"WScript.Echo test_units({call.Name}({Script(call.Text)}))")));
    var expected = calls.Select(call => "<" + string.Concat(Oracle(call.Name, call.Text).Select(unit => $"{(int)unit},")));
    Assert.That(lines, Is.EqualTo(expected));
  }

  /// <summary>The trim of .NET itself, by its white space or by the characters of ECMA-262.</summary>
  private static string Oracle(string function, string text) {
    var ecma = _ecma.Select(unit => (char)unit).ToArray();
    return function switch {
      "N" => text.Trim(),
      "NS" => text.TrimStart(),
      "NE" => text.TrimEnd(),
      "E" => text.Trim(ecma),
      "ES" => text.TrimStart(ecma),
      _ => text.TrimEnd(ecma)
    };
  }

  private static IrModule Chosen(IrType type, IrConst literal) {
    var number = L("x", type);
    return new("M", [
      Function("F", type, [number], new IrIf(Bin(IrBinaryOp.Less, R(number), type == IrType.F32 ? F32(0) : F64(0)), Block(new IrReturn(literal)), null), new IrReturn(R(number)))
    ]);
  }

  private static IEnumerable<TestCaseData> NaNs() {
    yield return new TestCaseData(IrType.F64, F64(double.NaN)).SetArgDisplayNames("Double");
    yield return new TestCaseData(IrType.F32, F32(float.NaN)).SetArgDisplayNames("Single");
  }

  [TestCaseSource(nameof(NaNs))]
  [Category("EndToEnd")]
  public void ANaN_RaisesWhereItIsReached(IrType type, IrConst nan) {
    var module = Chosen(type, nan);
    Assert.That(VBScriptEmitter.Check(module), Is.Empty);
    const string Driver = """
      Sub test_try(ByVal x)
        Dim v
        On Error Resume Next
        v = "none"
        v = F(x)
        WScript.Echo Err.Source & "|" & v
      End Sub
      test_try 2
      test_try -1
      """;
    Assert.That(RunLines(Emit(module), Driver), Is.EqualTo(new[] { "|2", "OverflowException|none" }));
  }

  private static readonly IrBinaryOp[] _comparisons = [IrBinaryOp.Equal, IrBinaryOp.NotEqual, IrBinaryOp.Less, IrBinaryOp.LessOrEqual, IrBinaryOp.Greater, IrBinaryOp.GreaterOrEqual];

  /// <summary>Functions of <c>x</c> and <c>y</c> that make an ordinary value of a NaN chosen for a negative <c>x</c>.</summary>
  private static IrModule Absorbing() {
    IrLocal x = L("x", IrType.F64), y = L("y", IrType.F64);
    var chosen = new IrConditional(Bin(IrBinaryOp.Less, R(x), F64(0)), F64(double.NaN), R(x));
    var nested = new IrConditional(Bin(IrBinaryOp.Less, R(y), F64(0)), R(y), chosen);
    var functions = new List<IrFunction>();
    void Add(IrType result, IrExpr value) => functions.Add(Function($"A{functions.Count}", result, [x, y], new IrReturn(value)));
    foreach (var number in new IrExpr[] { F64(double.NaN), chosen, nested }) {
      Add(IrType.I32, new IrIntrinsic(IrIntrinsicOp.ToInt32, IrType.I32, [number]));
      Add(IrType.U32, new IrIntrinsic(IrIntrinsicOp.ToUint32, IrType.U32, [number]));
      foreach (var op in _comparisons) {
        Add(IrType.Bool, Bin(op, number, R(y)));
        Add(IrType.Bool, Bin(op, number, F64(1)));
        Add(IrType.Bool, Bin(op, R(y), number));
        Add(IrType.Bool, Bin(op, F64(1), number));
      }
    }

    return new("M", functions);
  }

  [Test]
  [Category("EndToEnd")]
  public void AChosenNaN_IsTheOrdinaryValueAnOperationMakesOfIt() {
    var module = Absorbing();
    var emitted = Emit(module);
    Assert.That(emitted, Does.Not.Contain("ply_nan"));
    (double X, double Y)[] inputs = [(-1, 1), (-1, -2), (1, 1), (2, 1), (1, 2), (0, 0)];
    var calls = module.Functions.SelectMany(function => inputs.Select(input => (function.Name, input.X, input.Y))).ToArray();
    var lines = RunLines(emitted, string.Join('\n', calls.Select(call => $"WScript.Echo test_fmt({call.Name}({call.X}, {call.Y}))")));
    Assert.That(lines.Zip(calls, (line, call) => $"{call}: {line}"),
      Is.EqualTo(calls.Select(call => $"{call}: {FormatExpected(IrInterpreter.Call(module, call.Name, [call.X, call.Y]))}")));
  }

  [Test]
  [Category("EndToEnd")]
  public void AComparisonWhoseOtherSideIsNoVariable_RaisesWhereItsNaNIsReached() {
    var module = ImportCSharp("""
      static double _calls;
      static double Next() => ++_calls;
      public static bool Called(double x) => (x < 0 ? double.NaN : x) < Next();
      public static bool Changed(double y) => y < (y++ < 0 ? double.NaN : y);
      """);
    const string Driver = """
      Sub test_try(ByVal f, ByVal x)
        Dim v
        On Error Resume Next
        v = "none"
        If f = 0 Then v = test_fmt(Called(x)) Else v = test_fmt(Changed(x))
        WScript.Echo Err.Source & "|" & v
      End Sub
      test_try 0, 0
      test_try 0, -1
      test_try 1, 0
      test_try 1, -1
      """;
    Assert.That(RunLines(Emit(module), Driver), Is.EqualTo(new[] { "|True", "OverflowException|none", "|True", "OverflowException|none" }));
  }

  [Test]
  public void ANaNOfAConstant_IsRefusedByName() {
    var nan = IrOperators.Bits(IrType.F64, double.NaN);
    IrModuleConst[] constants = [new("table", IrType.Array(IrType.F64), [0, nan]), new("one", IrType.F64, [nan])];
    foreach (var constant in constants) {
      var problems = VBScriptEmitter.Check(new("M", [], [constant]));
      Assert.That(problems.Select(problem => (problem.Code, problem.Message)), Is.EqualTo(new[] { ("PLY2650", $"construct 'NaN in the constant {constant.Name}' cannot be emitted as VBScript") }));
    }
  }

  [Test]
  [Category("EndToEnd")]
  public void AnInfinity_IsTheLargestDoubleOfItsSign() {
    var number = L("x", IrType.F64);
    var module = new IrModule("M", [
      Function("Below", IrType.Bool, [number], new IrReturn(Bin(IrBinaryOp.Less, R(number), F64(double.PositiveInfinity)))),
      Function("Above", IrType.Bool, [number], new IrReturn(Bin(IrBinaryOp.Greater, R(number), F64(double.NegativeInfinity)))),
      Function("Top", IrType.F64, [], new IrReturn(F64(double.PositiveInfinity)))
    ]);
    const string Driver = """
      WScript.Echo test_fmt(Below(1.7976931348623155E+308)) & test_fmt(Below(0)) & test_fmt(Below(Top()))
      WScript.Echo test_fmt(Above(-1.7976931348623155E+308)) & test_fmt(Above(0)) & test_fmt(Above(-Top()))
      """;
    Assert.That(RunLines(Emit(module), Driver), Is.EqualTo(new[] { "TrueTrueFalse", "TrueTrueFalse" }));
  }

}
