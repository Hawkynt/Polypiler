using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Strings;
using Polypiler.Prototype.Testing;
using IrText = Polypiler.Core.IR.Strings.IrText;
using static Polypiler.Tests.IR.EncodedStrings;

namespace Polypiler.Tests.IR;

/// <summary>
/// The encoded strings of #379 held against the languages whose strings they model (test design 2, 7
/// and the measurements of the issue). Every line the Rust twin (<c>twins.rs</c>, a UTF-8 <c>str</c>) and
/// the Python twin (<c>twins.py</c>, scalars, Latin-1 and ASCII) printed into <c>rust.expected</c> and
/// <c>python.expected</c> is replayed through the interpreter; .NET is the C# twin and runs in the test
/// itself; <c>fuzz.rs</c> is the measurement of 100 000 byte strings against <c>String::from_utf8</c>.
/// The tests of the category <c>ExternalInterop</c> run rustc and CPython again and compare with what is
/// recorded.
/// </summary>
[TestFixture]
public sealed class StringTwinTests {

  private static readonly string _directory = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "ir", "string");

  private static IrIntrinsic Utf8Text(string hex) => Units(TextEncoding.Utf8, true, FromHex(hex));

  private static string Shown(object? outcome) => outcome switch {
    IrText text => Hex(text.Units),
    bool truth => truth ? "true" : "false",
    string trap => trap.Replace("trap InvalidCast", "trap", StringComparison.Ordinal),
    _ => Convert.ToInt64(outcome, CultureInfo.InvariantCulture).ToString("X", CultureInfo.InvariantCulture)
  };

  private static string Decimal(object? value) => Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);

  /// <summary>What the operations of the IR give for a recorded line of a twin, written as the twin writes it.</summary>
  private static string Replayed(string line) {
    var words = line.Split(' ');
    var unit = words[1] == "scalar" ? IndexUnit.Scalar : IndexUnit.CodeUnit;
    return words switch {
      ["len", _, var text, _] => $"len {words[1]} {text} {Decimal(Run(Length(Utf8Text(text), unit)))}",
      ["at", _, var text, var index, _] => $"at {words[1]} {text} {index} {Shown(Run(At(Utf8Text(text), long.Parse(index, CultureInfo.InvariantCulture), unit)))}",
      ["slice", var text, var start, var length, ..] => $"slice {text} {start} {length} " + Shown(Outcome(Slice(Utf8Text(text), long.Parse(start, CultureInfo.InvariantCulture), long.Parse(length, CultureInfo.InvariantCulture), IndexUnit.CodeUnit, SliceBoundary.Trap))) switch {
        "trap" => "trap",
        var units => "ok " + units
      },
      ["cmp", var left, var right, _] => $"cmp {left} {right} {Decimal(Run(Compare(Utf8Text(left), Utf8Text(right))))}",
      ["eq", var left, var right, _] => $"eq {left} {right} {Shown(Run(Equal(Utf8Text(left), Utf8Text(right))))}",
      ["concat", var left, var right, _] => $"concat {left} {right} {Shown(Run(Concat(Utf8Text(left), Utf8Text(right))))}",
      ["validate", var bytes, _] => $"validate {bytes} {(Outcome(FromUnits(TextEncoding.Utf8, UnitsPolicy.Validate, FromHex(bytes))) is IrText ? "ok" : "trap")}",
      ["lossy", var bytes, _] => $"lossy {bytes} {Shown(Run(FromUnits(TextEncoding.Utf8, UnitsPolicy.Lossy, FromHex(bytes))))}",
      ["latin1", "len", var bytes, _] => $"latin1 len {bytes} {Decimal(Run(Length(Units(TextEncoding.Latin1, true, FromHex(bytes)), IndexUnit.Scalar)))}",
      ["latin1", "at", var bytes, var index, _] => $"latin1 at {bytes} {index} {Shown(Run(At(Units(TextEncoding.Latin1, true, FromHex(bytes)), long.Parse(index, CultureInfo.InvariantCulture), IndexUnit.Scalar)))}",
      ["ascii", "validate", var bytes, _] => $"ascii validate {bytes} {(Outcome(FromUnits(TextEncoding.Ascii, UnitsPolicy.Validate, FromHex(bytes))) is IrText ? "ok" : "trap")}",
      _ => throw new InvalidDataException($"'{line}' is no line of a twin")
    };
  }

  /// <summary>Test design 2 and 7 against Rust: every line of <c>rust.expected</c> is what the operations give.</summary>
  [TestCase("rust.expected", 800)]
  [TestCase("python.expected", 250)]
  public void EveryRecordedLine_IsWhatTheOperationsGive(string file, int least) {
    var lines = File.ReadAllLines(Path.Combine(_directory, file));
    Assert.That(lines, Has.Length.GreaterThan(least));
    Assert.That(lines.Select(Replayed), Is.EqualTo(lines));
  }

  [Test]
  public void AReplayedLineOfNoKind_IsRefused() => Assert.That(() => Replayed("upper 61 41"), Throws.TypeOf<InvalidDataException>());

  private static readonly string[] _dotNetTexts = ["", "a", "né", "\U0001F600", "a\U0001F600b", "～", "\uD800", "a\uDC00b", "􏿿", "\uDE00\uD83D"];

  /// <summary>Test design 2 and 4 against C#: .NET's <c>string</c> is UTF-16 that may hold a lone surrogate.</summary>
  [Test]
  public void Utf16_IsWhatDotNetGives() {
    var strict = new UnicodeEncoding(false, false, true);
    foreach (var text in _dotNetTexts) {
      var units = text.Select(unit => (ushort)unit).ToArray();
      var value = Units(TextEncoding.Utf16Le, false, units);
      Assert.That(Run(Length(value, IndexUnit.CodeUnit)), Is.EqualTo(text.Length), text);
      Assert.That(Run(Length(value, IndexUnit.Scalar)), Is.EqualTo(text.EnumerateRunes().Count()), text);
      for (var index = 0; index < text.Length; ++index)
        Assert.That(Run(At(value, index, IndexUnit.CodeUnit)), Is.EqualTo((int)text[index]), text);

      var bytes = units.SelectMany(unit => new[] { (byte)unit, (byte)(unit >> 8) }).ToArray();
      bool valid;
      try {
        strict.GetString(bytes);
        valid = true;
      } catch (DecoderFallbackException) {
        valid = false;
      }

      Assert.That(Outcome(FromUnits(TextEncoding.Utf16Le, UnitsPolicy.Validate, units)) is IrText, Is.EqualTo(valid), text);
      Assert.That(((IrText)Run(FromUnits(TextEncoding.Utf16Le, UnitsPolicy.Lossy, units))!).Units, Is.EqualTo(Encoding.Unicode.GetString(bytes).Select(unit => (ushort)unit)), text);
      foreach (var other in _dotNetTexts)
        Assert.That(Run(Compare(value, Units(TextEncoding.Utf16Le, false, [.. other.Select(unit => (ushort)unit)]))),
          Is.EqualTo(Math.Sign(string.CompareOrdinal(text, other))), $"{text} {other}");
    }
  }

  /// <summary>.NET's own UTF-8 decoder replaces maximal subparts too: a third implementation agrees with the lossy lines of Rust.</summary>
  [Test]
  public void Utf8Lossy_IsWhatDotNetGives() {
    var lossy = File.ReadAllLines(Path.Combine(_directory, "rust.expected")).Where(line => line.StartsWith("lossy ", StringComparison.Ordinal)).ToList();
    Assert.That(lossy, Has.Count.GreaterThan(10));
    foreach (var line in lossy) {
      var bytes = FromHex(line.Split(' ')[1]);
      var expected = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString([.. bytes.Select(unit => (byte)unit)]));
      Assert.That(Utf.Lossy(TextEncoding.Utf8, bytes), Is.EqualTo(expected.Select(unit => (ushort)unit)), line);
    }
  }

  private static readonly byte[] _interesting = [
    0x00, 0x41, 0x7F, 0x80, 0x8F, 0x90, 0x9F, 0xA0, 0xBF, 0xC0, 0xC1, 0xC2, 0xDF, 0xE0, 0xE1, 0xEC, 0xED, 0xEE,
    0xEF, 0xF0, 0xF1, 0xF3, 0xF4, 0xF5, 0xFF
  ];

  /// <summary>The generator of <c>fuzz.rs</c>, step for step: SplitMix64 and the two halves of the strings.</summary>
  private sealed class Fuzz(ulong seed) {

    private ulong _state = seed;

    private ulong Next() {
      this._state += 0x9E3779B97F4A7C15;
      var z = this._state;
      z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
      z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
      return z ^ (z >> 31);
    }

    private int Scalar() {
      var r = this.Next();
      var middle = 0x800 + ((r >> 8) % 0xF800);
      var value = (r % 4) switch {
        0 => (r >> 8) % 0x80,
        1 => 0x80 + ((r >> 8) % 0x780),
        // The surrogates are no scalars: the range above them takes their place.
        2 => middle is >= 0xD800 and < 0xE000 ? middle + 0x800 : middle,
        _ => 0x10000 + ((r >> 8) % 0x100000)
      };
      return (int)value;
    }

    public ushort[] Generate() {
      if (this.Next() % 2 == 0) {
        var length = this.Next() % 13;
        var bytes = new ushort[length];
        for (var index = 0; index < bytes.Length; ++index) {
          var r = this.Next();
          bytes[index] = r % 4 == 0 ? (ushort)((r >> 8) & 0xFF) : _interesting[(int)((r >> 8) % 25)];
        }

        return bytes;
      }

      var count = this.Next() % 5;
      var units = new List<ushort>();
      for (var index = 0UL; index < count; ++index)
        units.AddRange(Utf.Encode(TextEncoding.Utf8, this.Scalar())!);

      var mutation = this.Next();
      if (mutation % 3 == 0 && units.Count > 0)
        units[(int)((mutation >> 8) % (ulong)units.Count)] = _interesting[(int)((mutation >> 32) % 25)];

      return [.. units];
    }

  }

  /// <summary>The line <c>fuzz.rs</c> prints for a byte string, given what validation and replacement give.</summary>
  private static string FuzzLine(ushort[] bytes, bool valid, IReadOnlyList<ushort> lossy) => $"{Hex(bytes)} {(valid ? "ok" : "trap")} {Hex(lossy)}\n";

  /// <summary>
  /// The measurement of the issue: 100 000 byte strings of SplitMix64 with the seed 172, each validated
  /// and replaced as <c>StrFromUnits</c> does under <see cref="UnitsPolicy.Validate"/> and
  /// <see cref="UnitsPolicy.Lossy"/>, agree with <c>String::from_utf8</c> and <c>String::from_utf8_lossy</c>:
  /// the count of valid strings and the FNV-1a hash of every line are those rustc's build of <c>fuzz.rs</c>
  /// printed into <c>fuzz.expected</c>.
  /// </summary>
  [Test]
  public void OneHundredThousandByteStrings_AgreeWithRust() {
    var fuzz = new Fuzz(172);
    var hash = 0xCBF29CE484222325UL;
    var valid = 0;
    for (var index = 0; index < 100_000; ++index) {
      var bytes = fuzz.Generate();
      var ok = Utf.IsWellFormed(TextEncoding.Utf8, bytes);
      valid += ok ? 1 : 0;
      foreach (var character in FuzzLine(bytes, ok, StringEvaluators.FromUnits(TextEncoding.Utf8, bytes, UnitsPolicy.Lossy).Units))
        hash = (hash ^ character) * 0x100000001B3UL;
    }

    Assert.That($"100000 {valid} {hash:X16}", Is.EqualTo(File.ReadAllText(Path.Combine(_directory, "fuzz.expected")).TrimEnd()));
  }

  private static (int ExitCode, string Output, string Errors) Start(string program, string directory, params string[] arguments) {
    var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = directory, StandardOutputEncoding = Encoding.UTF8 };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);

    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEndAsync();
    var errors = process.StandardError.ReadToEndAsync();
    process.WaitForExit();
    return (process.ExitCode, output.Result.Replace("\r\n", "\n", StringComparison.Ordinal), errors.Result);
  }

  /// <summary>The recorded outputs of the Rust programs are what rustc's build prints today; the fuzz program also with every line.</summary>
  [TestCase("twins.rs", "rust.expected")]
  [TestCase("fuzz.rs", "fuzz.expected")]
  [Category("ExternalInterop")]
  public void RustTwin_PrintsWhatIsRecorded(string source, string recorded) {
    var directory = Directory.CreateTempSubdirectory("ply-string-").FullName;
    try {
      var program = Path.Combine(directory, Path.GetFileNameWithoutExtension(source) + (OperatingSystem.IsWindows() ? ".exe" : ""));
      var build = Start("rustc", directory, "--edition", "2021", "-O", "-o", program, Path.Combine(_directory, source));
      Assert.That(build.ExitCode, Is.Zero, build.Errors);
      var run = Start(program, directory);
      Assert.That(run.Output, Is.EqualTo(File.ReadAllText(Path.Combine(_directory, recorded)).Replace("\r\n", "\n", StringComparison.Ordinal)));
      if (source != "fuzz.rs")
        return;

      // Every line, so that a disagreement names its byte string rather than a hash.
      var lines = Start(program, directory, "--lines").Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
      var fuzz = new Fuzz(172);
      for (var index = 0; index < 100_000; ++index) {
        var bytes = fuzz.Generate();
        Assert.That(FuzzLine(bytes, Utf.IsWellFormed(TextEncoding.Utf8, bytes), Utf.Lossy(TextEncoding.Utf8, bytes)), Is.EqualTo(lines[index] + "\n"), $"string {index}");
      }
    } finally {
      Directory.Delete(directory, true);
    }
  }

  /// <summary>The recorded output of the Python twin is what CPython prints today.</summary>
  [Test]
  [Category("ExternalInterop")]
  public void PythonTwin_PrintsWhatIsRecorded() {
    var run = Start(PythonOracle.Interpreter, _directory, "-I", "-B", "-X", "utf8", Path.Combine(_directory, "twins.py"));
    Assert.That(run.ExitCode, Is.Zero, run.Errors);
    Assert.That(run.Output, Is.EqualTo(File.ReadAllText(Path.Combine(_directory, "python.expected")).Replace("\r\n", "\n", StringComparison.Ordinal)));
  }

}
