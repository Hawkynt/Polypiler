using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Tests.BigInt;
using static Polypiler.Tests.Backends.VBScript.VBScriptTestHost;

namespace Polypiler.Tests.Backends.VBScript;

/// <summary>
/// The integers of any size in VBScript (#3499): a number up to 2^53 - 1, an array of limbs beyond it. The
/// interpreter, whose arithmetic is checked against CPython, and node are the oracles.
/// </summary>
[TestFixture]
public sealed class VBScriptBigIntTests {

  private static readonly IrLocal _a = L("a", IrType.BigInt), _b = L("b", IrType.BigInt);

  private static IrBigConst Big(BigInteger value) => new(value);

  private static IrFunction F(string name, IrLocal[] parameters, IrExpr result) => Function(name, result.Type, parameters, new IrReturn(result));

  /// <summary>Prints any value of the tests: an integer of any size in hexadecimal, <c>x</c> before it; a number to 15 digits with what they leave.</summary>
  internal const string Show = """

    Function show(ByVal v)
      Dim i, s
      If IsArray(v) Then
        If UBound(v) < 3 Then show = "a short array" : Exit Function
        If v(UBound(v)) = 0 Then show = "a limb 0 at the top" : Exit Function
        If UBound(v) = 3 And v(3) < 32 Then show = "an array for a number" : Exit Function
        For i = UBound(v) To 1 Step -1
          If v(i) < 0 Or v(i) > 16777215 Or v(i) <> Int(v(i)) Then show = "no limb" : Exit Function
          s = s & Right("00000" & Hex(CLng(v(i))), 6)
        Next
        If v(0) = 1 Then show = "x" Else show = "-x"
      ElseIf VarType(v) = 8 Then
        show = v
        Exit Function
      ElseIf VarType(v) = 11 Then
        If v Then show = "true" Else show = "false"
        Exit Function
      Else
        v = CDbl(v)
        If InStr(CStr(v), "INF") > 0 Then show = "infinite" : Exit Function
        If v <> Int(v) Or Abs(v) > 9007199254740992.0 Then
          For i = 0 To 1100
            If v = Int(v) Then Exit For
            v = v * 2
          Next
          s = "/" & i
          For i = 0 To 1100
            If Abs(v) < 9007199254740992.0 Then Exit For
            v = v / 2
          Next
          s = "*" & i & s
        End If
        show = digits(Abs(v)) & s
        If v < 0 Then show = "-x" & show Else show = "x" & show
        Exit Function
      End If
      Do While Left(s, 1) = "0" And Len(s) > 1
        s = Mid(s, 2)
      Loop
      show = show & s
    End Function
    Function digits(ByVal v)
      Dim h
      h = Int(v / 16777216.0)
      digits = Hex(CLng(v - h * 16777216.0))
      If h > 0 Then digits = Hex(CLng(h)) & Right("00000" & digits, 6)
    End Function
    Sub run(ByVal name, ByVal n, ByVal x, ByVal y)
      Dim v, f
      Set f = GetRef(name)
      On Error Resume Next
      Select Case n
        Case 0 : v = f()
        Case 1 : v = f(x)
        Case 2 : v = f(x, y)
      End Select
      If Err.Number <> 0 Then
        WScript.Echo "raise " & Err.Source
      Else
        x = show(v)
        If Err.Number <> 0 Then x = "show " & Err.Description
        WScript.Echo x
      End If
    End Sub

    """;

  private static string Hexadecimal(BigInteger value) {
    var text = BigInteger.Abs(value).ToString("X", CultureInfo.InvariantCulture).TrimStart('0');
    return (value.Sign < 0 ? "-x" : "x") + (text.Length == 0 ? "0" : text);
  }

  /// <summary>What <see cref="Show"/> prints for a <c>Double</c>.</summary>
  private static string Number(double value) {
    if (value == Math.Floor(value) && Math.Abs(value) <= 9007199254740992.0)
      return Hexadecimal((BigInteger)value);
    var (up, down) = (0, 0);
    for (; value != Math.Floor(value); ++up)
      value *= 2;
    for (; Math.Abs(value) >= 9007199254740992.0; ++down)
      value /= 2;
    return $"{Hexadecimal((BigInteger)value)}*{down}/{up}";
  }

  /// <summary>The outcome of the interpreter as the script prints it. Past the largest <c>Double</c> Microsoft's cscript raises its overflow, Wine's gives an infinity.</summary>
  private static string Expected(IrModule module, string function, object[] arguments) {
    try {
      return IrInterpreter.Call(module, function, arguments) switch {
        bool truth => truth ? "true" : "false",
        double number when double.IsInfinity(number) => "infinite",
        double number => Number(number),
        string text => text,
        BigInteger integer => Hexadecimal(integer),
        var word => Hexadecimal(BigInteger.Parse(Convert.ToString(word, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture))
      };
    } catch (IrException exception) {
      return "raise " + exception.Class.Name;
    }
  }

  internal static string Literal(object value) {
    if (value is double number)
      return number == Math.Floor(number) && Math.Abs(number) < 1e15 ? number.ToString("F1", CultureInfo.InvariantCulture) : number.ToString("E17", CultureInfo.InvariantCulture);
    var integer = BigInteger.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture);
    return BigInteger.Abs(integer) >= BigInteger.One << 53 ? $"Array({integer.Sign}, {string.Join(", ", Limbs(BigInteger.Abs(integer)))})"
      : integer.ToString(CultureInfo.InvariantCulture) + (BigInteger.Abs(integer) > int.MaxValue ? ".0" : "");
  }

  private static IEnumerable<string> Limbs(BigInteger magnitude) {
    for (; !magnitude.IsZero; magnitude >>= 24)
      yield return (magnitude & 0xFFFFFF).ToString(CultureInfo.InvariantCulture);
  }

  /// <summary>The name of each function in the script, where <c>And</c> or <c>join</c> is another one: they stand in the order of the module, behind the classes.</summary>
  private static Dictionary<string, string> Names(IrModule module, string script) {
    var written = Regex.Matches(script, @"^(?:Function|Sub) (\w+)\(", RegexOptions.Multiline).Select(match => match.Groups[1].Value).Where(name => name != "ply_init").TakeLast(module.Functions.Count);
    return module.Functions.Zip(written).ToDictionary(pair => pair.First.Name, pair => pair.Second);
  }

  /// <summary>Holds every call of a module to the interpreter.</summary>
  internal static void Compare(IrModule module, IEnumerable<(string Function, object[] Arguments)> calls) {
    Assert.That(VBScriptEmitter.Check(module), Is.Empty);
    var all = calls.ToList();
    // An infinity and a NaN have no form in VBScript an argument could have.
    all.RemoveAll(call => call.Arguments.Any(argument => argument is double number && !double.IsFinite(number)));
    var script = Emit(module);
    var names = Names(module, script);
    var driver = string.Join('\n', all.Select(call => {
      var arguments = call.Arguments.Select(Literal).Concat(["0", "0"]).Take(2);
      return $"run \"{names[call.Function]}\", {call.Arguments.Length}, {string.Join(", ", arguments)}";
    }));
    var lines = RunLines(script, Show + driver);
    Assert.That(lines, Has.Count.EqualTo(all.Count));
    var mismatches = all.Zip(lines, (call, actual) => (call, Actual: actual.Contains("VBScript", StringComparison.Ordinal) ? "infinite" : actual, Expected: Expected(module, call.Function, call.Arguments)))
      .Where(result => result.Expected != result.Actual)
      .Select(result => $"{result.call.Function}({string.Join(", ", result.call.Arguments)}): {result.Actual}, the interpreter {result.Expected}").ToList();
    Assert.That(mismatches.Take(20), Is.Empty, $"{mismatches.Count} of {all.Count} mismatch");
  }

  /// <summary>#3499, test design 2 and 5: every operation at the limits of each width.</summary>
  [Test]
  [Category("EndToEnd")]
  public void EveryOperation_GivesWhatTheInterpreterGives() => Compare(BigIntCases.Module(), BigIntCases.Calls());

  private static readonly IrBinaryOp[] _arithmetic = [
    IrBinaryOp.Add, IrBinaryOp.Subtract, IrBinaryOp.Multiply, IrBinaryOp.Divide, IrBinaryOp.Remainder, IrBinaryOp.And, IrBinaryOp.Or, IrBinaryOp.Xor, IrBinaryOp.Less
  ];

  private static IrModule Arithmetic() => new("M", [.. _arithmetic.Select(op => F($"Op{op}", [_a, _b], Bin(op, new IrLocalRef(_a), new IrLocalRef(_b))))]);

  /// <summary>#3499, test design 3: both sides of 2^53 - 1 and of the limbs, and the pairs that make algorithm D correct its digit.</summary>
  [Test]
  [Category("EndToEnd")]
  public void TheFormsMeet_AtTheirLimits() {
    BigInteger P(int bits) => BigInteger.One << bits;
    BigInteger[] edges = [2, 3, P(24) - 1, P(24), P(48) - 1, P(48), P(53) - 1, P(53), P(53) + 1, P(72) - 1, P(72), -P(24), 1 - P(53), -P(53), -P(72)];
    var pairs = edges.SelectMany(left => edges.Select(right => (left, right)))
      // The estimate of a digit is one or two too large, and the rare step that adds the divisor back.
      .Concat([(P(95) + 0, P(71) + 1), (P(96) - 1, P(72) - P(48) + 1), ((P(23) << 72) + 3, (P(23) << 48) + P(24) * 5 + 1), (P(143) - P(71), P(71) + P(24) - 1), ((P(47) << 48) + (P(24) - 2), (P(23) << 48) + 1)]);
    Compare(Arithmetic(), pairs.SelectMany(pair => _arithmetic.Select(op => ($"Op{op}", new object[] { pair.Item1, pair.Item2 }))));
  }

  /// <summary>#3499, test design 3: random operands up to 1000 bits, runs of ones and of zeros among them.</summary>
  [Test]
  [Category("EndToEnd")]
  public void RandomOperands_GiveWhatTheInterpreterGives() {
    var random = new Random(3499);
    BigInteger Next() {
      var bytes = new byte[random.Next(1, 126)];
      random.NextBytes(bytes);
      for (var index = random.Next(2) * bytes.Length; index < bytes.Length; ++index)
        bytes[index] = random.Next(3) switch { 0 => 0, 1 => 255, _ => bytes[index] };
      return new(bytes);
    }

    Compare(Arithmetic(), Enumerable.Range(0, 1200).Select(index => ($"Op{_arithmetic[index % _arithmetic.Length]}", new object[] { Next(), Next() })));
  }

  /// <summary>#3499, test design 4: ties, their neighbours, a sticky bit far below, the largest finite number and what is beyond it.</summary>
  [Test]
  [Category("EndToEnd")]
  public void AConversionToDouble_RoundsToTheNearest() {
    var tops = new[] { 0, 1, 2, 3 }.Select(low => (BigInteger.One << 53) + low).Concat([(BigInteger.One << 54) - 1, (BigInteger.One << 54) + 2, (BigInteger.One << 54) + 6]);
    var values = tops.SelectMany(top => new[] { 0, 1, 9, 11, 19, 43, 64, 900 }.SelectMany(shift => new[] { -1, 0, 1 }.Select(near => (top << shift) + near)))
      .Concat([(BigInteger)double.MaxValue, (BigInteger)double.MaxValue + 1, (BigInteger.One << 1024) - 1, BigInteger.One << 1024, BigInteger.One << 2000]);
    Compare(new("M", [F("ToDouble", [_a], new IrConvert(IrType.F64, new IrLocalRef(_a)))]), values.SelectMany(value => new[] { value, -value }).Select(value => ("ToDouble", new object[] { value })));
  }

  /// <summary>#3499, test design 2 and 5: each fixed width, wrapping and trapping, at its limits and one past; 64 bits and back without a <c>Double</c> between.</summary>
  [Test]
  [Category("EndToEnd")]
  public void AConversionToAFixedWidth_WrapsOrTraps() {
    IrType[] types = [IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64];
    var functions = types.SelectMany(type => new[] { IrConversion.Wrap, IrConversion.Trap }.Select(contract => F($"{contract}{type.Kind}", [_a], new IrConvert(type, new IrLocalRef(_a), contract))))
      .Concat(types.Select(type => F($"Cut{type.Kind}", [_a], new IrConvert(IrType.BigInt, new IrConvert(type, new IrLocalRef(_a), IrConversion.Wrap))))).ToList();
    var values = types.SelectMany(type => new[] { (BigInteger)IrOperators.Minimum(type), (BigInteger)IrOperators.Maximum(type) }).SelectMany(limit => new[] { limit - 1, limit, limit + 1 })
      .Concat([BigInteger.One << 64, 1 - (BigInteger.One << 70), (BigInteger.One << 62) + (BigInteger.One << 20)]).Distinct().ToList();
    Compare(new("M", functions), functions.SelectMany(function => values.Select(value => (function.Name, new object[] { value }))));
  }

  /// <summary>#3499, test design 2: a mask of the low 64 bits a <c>Double</c> holds is taken from the integer itself, whichever operand it is.</summary>
  [Test]
  [Category("EndToEnd")]
  public void AMaskOfTheLowBits_IsExact() {
    IrFunction Masked(string name, IrType type, long mask, bool first) {
      IrExpr low = new IrConvert(type, new IrLocalRef(_a), IrConversion.Wrap), bits = new IrConst(type, mask);
      return F(name, [_a], first ? Bin(IrBinaryOp.And, bits, low) : Bin(IrBinaryOp.And, low, bits));
    }

    var module = new IrModule("M", [Masked("Bit", IrType.I64, 1, false), Masked("Low", IrType.U64, 255, true), Masked("Wide", IrType.I64, (1L << 53) - 1, false)]);
    BigInteger[] values = [0, 5, -1, -256, long.MaxValue, long.MinValue, ulong.MaxValue, BigInteger.Pow(3, 50), -BigInteger.Pow(3, 50)];
    Compare(module, module.Functions.SelectMany(function => values.Select(value => (function.Name, new object[] { value }))));
  }

  /// <summary>#3499, test design 1: BigInt of JavaScript gives what node gives.</summary>
  [Test]
  [Category("EndToEnd")]
  public void TheBigIntsOfAScript_ComputeWhatNodeComputes() {
    var imported = JavaScriptFrontend.Import("bigints.js", GoBigIntCases.Script);
    Assert.That(imported.Module, Is.Not.Null, string.Join("\n", imported.Diagnostics));
    var module = VBScriptEmitter.Legalize(imported.Module!, () => PrecomputedImplementations.Module);
    Assert.That(VBScriptEmitter.Check(module), Is.Empty);
    var script = Emit(module);
    var names = Names(module, script);
    // The integers are printed by the script's own toString, which text() gives between angle brackets.
    static string Argument(object value) => value is byte[] bytes ? $"Array({string.Join(", ", bytes)})" : Literal(value);
    var driver = new List<string> {
      """
      Function plain(ByVal v, ByVal kind)
        If kind = 0 Then
          plain = v
        ElseIf kind = 1 Then
          plain = Mid(text(v), 2, Len(text(v)) - 2)
        Else
          plain = "[" & Join(v, ",") & "]"
        End If
      End Function
      Dim given
      """
    };
    foreach (var (call, _) in GoBigIntCases.Calls) {
      var kind = call.Method switch { "text" => 0, "split" => 2, _ => 1 };
      driver.Add(call.Arguments is [byte[] bytes]
        ? $"given = {Argument(bytes)}\nWScript.Echo plain({names[call.Method]}(given), {kind}) & \" | \" & plain(given, 2)"
        : $"WScript.Echo plain({names[call.Method]}({string.Join(", ", call.Arguments.Select(Argument!))}), {kind})");
    }

    var lines = RunLines(script, string.Join('\n', driver));
    Assert.That(lines, Has.Count.EqualTo(GoBigIntCases.Calls.Count), () => $"{string.Join('\n', lines)}\n{script}");
    Assert.That(GoBigIntCases.Calls.Zip(lines).Where(pair => pair.First.Value != pair.Second).Select(pair => $"{pair.First.Call}: {pair.Second}, node {pair.First.Value}"), Is.Empty);
  }

  /// <summary>#3499, test design 6: the forms of a constant; a large one is one variable, whatever reads it, set before the global that reads it.</summary>
  [Test]
  public void AConstant_IsANumberOrOneVariable() {
    var large = BigInteger.Pow(10, 30);
    var global = new IrGlobal("Start", IrType.BigInt, Big(-large));
    var module = new IrModule("M", [
      F("Small", [_a], Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Add, new IrLocalRef(_a), Big(-7)), Big(9007199254740991))),
      F("Large", [_a], Bin(IrBinaryOp.Multiply, Bin(IrBinaryOp.Add, new IrLocalRef(_a), Big(large)), Big(large)))
    ]) { Globals = [global] };
    var script = Emit(module);
    Assert.Multiple(() => {
      Assert.That(script, Does.Contain("Small = ply_big_add(ply_big_add(a, -7), 9007199254740991.0)"));
      Assert.That(script, Does.Contain("Large = ply_big_mul(ply_big_add(a, ply_big1), ply_big1)"));
      Assert.That(script.Split("= Array(1, 0, 0, "), Has.Length.EqualTo(1), "no trailing zero limbs are invented");
      Assert.That(script, Does.Match(@"  ply_big\d = Array\(1, \d+, \d+, \d+, \d+, \d+\)\n"));
      Assert.That(script.IndexOf("ply_big2 = Array(-1, ", StringComparison.Ordinal), Is.GreaterThan(0).And.LessThan(script.IndexOf("Start = ply_big2", StringComparison.Ordinal)));
    });
  }

  /// <summary>#3499, test design 7: a local, a global and an element nothing was stored into are zero; an element and a list keep what they are given.</summary>
  [Test]
  [Category("EndToEnd")]
  public void APlaceOfTheType_KeepsItsValue() {
    var local = L("unset", IrType.BigInt);
    var items = L("items", IrType.Array(IrType.BigInt));
    var list = L("list", IrType.List(IrType.BigInt));
    var global = new IrGlobal("Total", IrType.BigInt, null);
    var large = BigInteger.One << 70;
    var module = new IrModule("M", [
      Function("Unset", IrType.BigInt, [], new IrDeclare(local, null), new IrReturn(R(local))),
      F("Total_of", [], new IrGlobalRef(global)),
      Function("Element", IrType.BigInt, [_a],
        new IrDeclare(items, new IrNewArray(IrType.Array(IrType.BigInt), I(3))),
        new IrStore(R(items), I(1), Big(large)),
        new IrReturn(Bin(IrBinaryOp.Add, new IrArrayLoad(R(items), I(0)), Bin(IrBinaryOp.Add, new IrArrayLoad(R(items), I(1)), R(_a))))),
      Function("Listed", IrType.BigInt, [_a],
        new IrDeclare(list, new IrCollection(IrCollectionOp.ListOf, IrType.List(IrType.BigInt), [Big(large), R(_a)])),
        new IrReturn(Bin(IrBinaryOp.Subtract, new IrCollection(IrCollectionOp.ListGet, IrType.BigInt, [R(list), I(0)]), new IrCollection(IrCollectionOp.ListGet, IrType.BigInt, [R(list), I(1)]))))
    ]) { Globals = [global] };
    // The interpreter leaves a place nothing was stored into without a value, so the values are written out.
    var lines = RunLines(Emit(module), $"{Show}run \"Unset\", 0, 0, 0\nrun \"Total_of\", 0, 0, 0\nrun \"Element\", 1, {Literal(large)}, 0\nrun \"Listed\", 1, {Literal(large)}, 0\nrun \"Listed\", 1, 5, 0");
    Assert.That(lines, Is.EqualTo(new[] { "x0", "x0", Hexadecimal(2 * large), "x0", Hexadecimal(large - 5) }));
  }

  /// <summary>#3499, test design 8: a search in a list compares values, which VBScript's own <c>=</c> does not do for arrays.</summary>
  [Test]
  [Category("EndToEnd")]
  public void ASearchInAList_ComparesValues([Values(IrTypeKind.BigInt, IrTypeKind.U64)] IrTypeKind kind) {
    var type = kind == IrTypeKind.BigInt ? IrType.BigInt : IrType.U64;
    var (list, sought) = (L("l", IrType.List(type)), L("x", type));
    IrExpr Value(ulong value) => type.IsBigInt ? Big(value) : C(type, unchecked((long)value));
    IrFunction Search(string name, IrType result, IrCollectionOp op) => Function(name, result, [sought],
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListOf, IrType.List(type), [Value(5), Value(ulong.MaxValue), Value(1UL << 60)])), new IrReturn(new IrCollection(op, result, [R(list), R(sought)])));
    object Argument(ulong value) => type.IsBigInt ? (object)(BigInteger)value : value;
    var module = new IrModule("M", [Search("Has", IrType.Bool, IrCollectionOp.ListContains), Search("At", IrType.I32, IrCollectionOp.ListIndexOfEquals)]);
    Compare(module, new[] { 5UL, 6UL, ulong.MaxValue, 1UL << 60, 1UL << 61 }.SelectMany(value => new[] { ("Has", new[] { Argument(value) }), ("At", new[] { Argument(value) }) }));
  }

}
