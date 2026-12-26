using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.VisualBasic;

/// <summary>
/// Strings split, padded and replaced (#3329), and numbers with a fixed number of digits (#3330), as
/// ECMA-262 defines them, in Visual Basic .NET: compiled by Roslyn with the options of the project,
/// integer checks on and off, they give the texts written out here and those of the interpreter.
/// </summary>
[TestFixture]
public sealed class VbNetEcmaTextTests {

  private static readonly IrLocal _text = new("text", IrType.String);
  private static readonly IrLocal _other = new("other", IrType.String);
  private static readonly IrLocal _unit = new("unit", IrType.U16);
  private static readonly IrLocal _count = new("count", IrType.I32);
  private static readonly IrLocal _number = new("number", IrType.F64);

  private static IrConst Int(int value) => new(IrType.I32, value);

  private static IrFunction Gives(string name, IrExpr value, params IrLocal[] parameters)
    => new(name, true, value.Type, [.. parameters], [], new IrBlock([new IrReturn(value)]));

  private static IrIntrinsic Split(IrExpr separator, IrExpr limit) => new(IrIntrinsicOp.StrSplit, IrType.Array(IrType.String), [new IrLocalRef(_text), separator, limit]);

  private static IrIntrinsic Pad(bool atStart, IrExpr length, IrExpr filler)
    => new(atStart ? IrIntrinsicOp.StrPadStart : IrIntrinsicOp.StrPadEnd, IrType.String, [new IrLocalRef(_text), length, filler]);

  private static IrFunction Fixed(int digits) => Gives("Fixed" + digits, NumberTextOperations.Fixed(IrIntrinsicOp.FixedEcma, new IrLocalRef(_number), digits), _number);

  private static IrModule Texts { get; } = new("Texts", [
    Gives("AtComma", Split(new IrStrConst(","), Int(-1)), _text),
    Gives("AtQuote", Split(new IrStrConst("\""), Int(-1)), _text),
    Gives("AtBreak", Split(new IrStrConst("\n"), Int(-1)), _text),
    Gives("AtPair", Split(new IrStrConst(", "), Int(-1)), _text),
    Gives("AtNothing", Split(new IrStrConst(""), Int(-1)), _text),
    Gives("AtUnit", Split(new IrLocalRef(_unit), Int(-1)), _text, _unit),
    Gives("AtUnitUpTo", Split(new IrLocalRef(_unit), new IrLocalRef(_count)), _text, _unit, _count),
    Gives("AtText", Split(new IrLocalRef(_other), Int(-1)), _text, _other),
    Gives("AtTextUpTo", Split(new IrLocalRef(_other), new IrLocalRef(_count)), _text, _other, _count),
    Gives("StartThree", Pad(true, Int(3), new IrStrConst("0")), _text),
    Gives("EndThree", Pad(false, Int(3), new IrStrConst(" ")), _text),
    Gives("StartNegative", Pad(true, Int(-1), new IrStrConst("0")), _text),
    Gives("StartBy", Pad(true, new IrLocalRef(_count), new IrStrConst("0")), _text, _count),
    Gives("EndBy", Pad(false, new IrLocalRef(_count), new IrStrConst("0")), _text, _count),
    Gives("StartWith", Pad(true, new IrLocalRef(_count), new IrLocalRef(_other)), _text, _count, _other),
    Gives("EndWith", Pad(false, new IrLocalRef(_count), new IrLocalRef(_other)), _text, _count, _other),
    Gives("First", new IrIntrinsic(IrIntrinsicOp.StrReplaceFirst, IrType.String, [new IrLocalRef(_text), new IrLocalRef(_other), new IrStrConst("+$&")]), _text, _other)
  ]);

  private static readonly int[] _digits = [.. Enumerable.Range(0, 21), 99, 100];

  private static IrModule Numbers { get; } = new("Numbers", [.. _digits.Select(Fixed)]);

  private static VisualBasicProfile Profile(bool removeIntegerChecks) => VisualBasicProfile.VbNetLatest with { RemoveIntegerChecks = removeIntegerChecks };

  private static string Written(IrModule module, VisualBasicProfile? profile = null) {
    var translation = VbNetFixtures.Translate(module, profile);
    Assert.That(translation.Problems, Is.Empty, string.Join("\n", translation.Problems));
    return translation.Source!;
  }

  private static Assembly Built(IrModule module, bool removeIntegerChecks = true) => VbNetFixtures.Load(Written(module, Profile(removeIntegerChecks)), null, removeIntegerChecks);

  private static object? Called(Assembly assembly, string name, params object?[] arguments) => VbNetFixtures.Procedure(assembly, name).Invoke(null, arguments);

  /// <summary>#3329, test design 1 to 3: the parts §22.1.3.23 gives.</summary>
  [TestCase("a,b,c", ",", -1, "a|b|c")]
  [TestCase("a, b", ", ", -1, "a|b")]
  [TestCase(",a,,", ",", -1, "|a||")]
  [TestCase("abc", ",", -1, "abc")]
  [TestCase("abc", "abc", -1, "|")]
  [TestCase("aaa", "aa", -1, "|a")]
  [TestCase("a,b,c", ",", 2, "a|b")]
  [TestCase("a,b,c", ",", 1, "a")]
  [TestCase("a,b,c", ",", 3, "a|b|c")]
  [TestCase("a,b,c", ",", 4, "a|b|c")]
  [TestCase("a,b,c", ",", int.MaxValue, "a|b|c")]
  [TestCase("abc", "", -1, "a|b|c")]
  [TestCase("abc", "", 2, "a|b")]
  public void ASplitString_HasThePartsOfEcma262(string text, string separator, int limit, string parts) {
    Assert.That(IrInterpreter.Call(Texts, "AtTextUpTo", [text, separator, limit]), Is.EqualTo(parts.Split('|')));
    foreach (var removed in new[] { true, false })
      Assert.That(Called(Built(Texts, removed), "AtTextUpTo", text, separator, limit), Is.EqualTo(parts.Split('|')));
  }

  /// <summary>#3329, test design 1 to 3, 6 and 7: every form on every pair of texts, as the interpreter; no part, a soft hyphen, a null character and a sharp s among them.</summary>
  [Test]
  public void EveryForm_GivesWhatTheInterpreterGives([Values] bool removeIntegerChecks) {
    string[] texts = ["", ",", ",,", "a,b,c", "a, b, c", "abc", "\"x\"y\"", "l1\nl2\n", "a\u00ADb", "\u00AD", "a\0b", "stra\u00DFe", "ss", "\uD83D\uDE00", "7", "-5"];
    string[] others = ["", ",", ", ", "abc", "\u00AD", "\0", "ss", "\u00DF", "b", "a,b,c", "\uDE00"];
    int[] counts = [int.MinValue, -1, 0, 1, 2, 3, 4, 5, 8, 11];
    var assembly = Built(Texts, removeIntegerChecks);
    Assert.Multiple(() => {
      foreach (var function in Texts.Functions) {
        IEnumerable<object[]> calls = texts.Select(text => new object[] { text });
        foreach (var parameter in function.Parameters.Skip(1))
          calls = calls.SelectMany(call => (parameter == _other ? others.Cast<object>() : parameter == _count ? counts.Cast<object>() : new object[] { (ushort)',', (ushort)0, (ushort)0xDE00 }).Select(value => (object[])[.. call, value]));
        foreach (var call in calls)
          Assert.That(Called(assembly, function.Name, call), Is.EqualTo(IrInterpreter.Call(Texts, function.Name, call)), $"{function.Name}({string.Join("; ", call)})");
      }
    });
  }

  /// <summary>#3329, test design 4 and 5: the texts of §22.1.3.17.</summary>
  [TestCase("StartWith", "x", 8, "abc", "abcabcax")]
  [TestCase("EndWith", "x", 8, "abc", "xabcabca")]
  [TestCase("EndWith", "x", 7, "abc", "xabcabc")]
  [TestCase("StartWith", "7", 3, "0", "007")]
  [TestCase("StartWith", "abc", 3, "0", "abc")]
  [TestCase("StartWith", "abc", 2, "0", "abc")]
  [TestCase("StartWith", "abc", 9, "", "abc")]
  public void APaddedString_IsTheOneOfEcma262(string function, string text, int length, string filler, string expected) {
    foreach (var removed in new[] { true, false })
      Assert.That(Called(Built(Texts, removed), function, text, length, filler), Is.EqualTo(expected));
  }

  /// <summary>#3329, test design 6: the first occurrence alone, and the replacement as it stands.</summary>
  [TestCase("a-b-c", "-", "a+$&b-c")]
  [TestCase("a-b-c", "a", "+$&-b-c")]
  [TestCase("a-b-c", "c", "a-b-+$&")]
  [TestCase("a-b-c", "x", "a-b-c")]
  [TestCase("abc", "", "+$&abc")]
  public void AReplacedString_IsTheOneOfEcma262(string text, string needle, string expected)
    => Assert.That(Called(Built(Texts), "First", text, needle), Is.EqualTo(expected));

  /// <summary>#3329, test design 8: no string has no parts, no padding and no occurrence.</summary>
  [Test]
  public void AStringOfNothing_Throws() {
    var assembly = Built(Texts);
    foreach (var (name, rest) in new (string, object?[])[] { ("AtComma", []), ("AtPair", []), ("AtTextUpTo", [",", 2]), ("AtTextUpTo", ["", -1]), ("StartThree", []), ("StartWith", [3, "ab"]), ("First", ["a"]) })
      Assert.That(() => Called(assembly, name, [null, .. rest]), Throws.InnerException.TypeOf<NullReferenceException>(), name);
    foreach (var (name, arguments) in new (string, object?[])[] { ("AtText", ["a", null]), ("StartWith", ["a", 3, null]) })
      Assert.That(() => Called(assembly, name, arguments), Throws.InnerException.TypeOf<NullReferenceException>(), name);
  }

  /// <summary>#3329: the framework's own member where it does what the IR does.</summary>
  [Test]
  public void AConstantSeparatorOrFiller_IsTheMemberOfTheFramework() {
    var source = Written(Texts);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("Return text.Split(\",\"c)\n"));
      Assert.That(source, Does.Contain("Return text.Split(System.Convert.ToChar(34))\n").And.Contain("Return text.Split(System.Convert.ToChar(10))\n"));
      Assert.That(source, Does.Contain("Return text.Split(New String() {\", \"}, System.StringSplitOptions.None)\n"));
      Assert.That(source, Does.Contain("Return text.Split(System.Convert.ToChar(unit))\n"));
      Assert.That(source, Does.Contain("Return text.PadLeft(3, \"0\"c)\n").And.Contain("Return text.PadRight(3, \" \"c)\n"));
      Assert.That(source, Does.Contain("Return text.PadLeft(System.Math.Max(count, 0), \"0\"c)\n"));
    });
  }

  /// <summary>#3329, test design 10.</summary>
  [Test]
  public void ACodePoint_IsRefusedByName() {
    var module = new IrModule("M", [Gives("F", new IrIntrinsic(IrIntrinsicOp.StrCodePointAt, IrType.I32, [new IrLocalRef(_text), Int(0)]), _text)]);
    Assert.That(VisualBasicEmitter.Check(module, VisualBasicProfile.VbNetLatest).Select(problem => problem.ToString()), Has.One.Contains("PLY2657").And.Contains("'StrCodePointAt'"));
  }

  /// <summary>#3330, test design 1, 2, 5 and 6: the texts of §21.1.3.3.</summary>
  [TestCase(3.14159, 2, "3.14")]
  [TestCase(1.005, 2, "1.00")]
  [TestCase(0.5, 0, "1")]
  [TestCase(1.5, 0, "2")]
  [TestCase(2.5, 0, "3")]
  [TestCase(-2.5, 0, "-3")]
  [TestCase(9.5, 0, "10")]
  [TestCase(0.125, 2, "0.13")]
  [TestCase(-0.125, 2, "-0.13")]
  [TestCase(0.375, 2, "0.38")]
  [TestCase(0.875, 2, "0.88")]
  [TestCase(0.25, 1, "0.3")]
  [TestCase(9.75, 1, "9.8")]
  [TestCase(1e21, 2, "1e+21")]
  [TestCase(-1e21, 2, "-1e+21")]
  [TestCase(999999999999999868928.0, 1, "999999999999999868928.0")]
  [TestCase(0.0, 2, "0.00")]
  [TestCase(-0.0, 2, "0.00")]
  [TestCase(-0.0, 0, "0")]
  [TestCase(-0.001, 2, "-0.00")]
  [TestCase(double.NaN, 2, "NaN")]
  [TestCase(double.PositiveInfinity, 2, "Infinity")]
  [TestCase(double.NegativeInfinity, 2, "-Infinity")]
  public void ANumberOfFixedDigits_IsTheTextOfEcma262(double number, int digits, string expected) {
    foreach (var removed in new[] { true, false })
      Assert.That(Called(Built(Numbers, removed), "Fixed" + digits, number), Is.EqualTo(expected));
  }

  /// <summary>#3330, test design 3, 4 and 7: ties of every digit, their neighbours and random numbers, against arbitrary precision.</summary>
  [Test]
  public void AnyNumber_HasTheTextOfTheInterpreter() {
    var random = new Random(3330);
    var assembly = Built(Numbers);
    foreach (var digits in _digits) {
      var written = VbNetFixtures.Procedure(assembly, "Fixed" + digits).CreateDelegate<Func<double, string>>();
      List<double> numbers = [double.Epsilon, double.MaxValue, 1e21, Math.BitDecrement(1e21), 0.1, 0.045, Math.ScaleB(1, -101), Math.ScaleB(3, -101), Math.ScaleB(5, -100), 4503599627370497.5, 2251799813685248.25];
      for (var pass = 0; pass < 300; ++pass) {
        // An odd number of halves of the last digit's binary place is a tie.
        var tie = Math.ScaleB(2 * random.NextInt64(1L << random.Next(1, 52)) + 1, -digits - 1);
        numbers.AddRange([tie, Math.BitIncrement(tie), Math.BitDecrement(tie), BitConverter.Int64BitsToDouble(random.NextInt64()), random.NextDouble() * Math.Pow(10, random.Next(-5, 20))]);
      }

      foreach (var number in numbers.SelectMany(number => new[] { number, -number }))
        if (written(number) != NumberTextOperations.FixedEcma(number, digits))
          Assert.Fail($"{number.ToString("R", CultureInfo.InvariantCulture)} to {digits} digits: {written(number)}, not {NumberTextOperations.FixedEcma(number, digits)}");
    }
  }

  /// <summary>#3330, test design 8: digits that are not exact are none.</summary>
  [TestCase("vbnet/vb16.9/net4.8")]
  [TestCase("vbnet/vb16.9/netstandard2.1")]
  public void AFrameworkWithoutExactDigits_RefusesThem(string profile)
    => Assert.That(VisualBasicEmitter.Check(new("M", [Fixed(2)]), VisualBasicProfile.Parse(profile)).Select(problem => problem.ToString()), Has.One.Contains("PLY2657").And.Contains("'FixedEcma'"));

  /// <summary>Every language version for .NET 10, and every framework in the last version.</summary>
  private static IEnumerable<string> Profiles() => VisualBasicProfile.NetAll.Select(profile => profile.Name)
    .Concat(VisualBasicFramework.All.Where(framework => framework != VisualBasicFramework.Default).Select(framework => "vbnet/vb16.9/" + framework.Name));

  /// <summary>#3329, test design 9, and #3330, 9: against the reference assemblies of each framework, without a warning.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void EveryProfile_CompilesAll(string name) {
    var plain = VisualBasicProfile.Parse(name);
    foreach (var module in VbNetCapabilities.Standard.Has(VbNetCapabilities.ShortestFloatText, plain) ? new[] { Texts, Numbers } : [Texts])
      foreach (var removed in new[] { true, false }) {
        var profile = plain with { RemoveIntegerChecks = removed };
        Assert.That(VbNetFixtures.Complaints(Written(module, profile), profile, ReferenceAssemblies.Of(profile.Framework!.Name), removed), Is.Empty);
      }
  }

}
