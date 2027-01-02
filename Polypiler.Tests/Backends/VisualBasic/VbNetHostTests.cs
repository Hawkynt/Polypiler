using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.VisualBasic;

/// <summary>
/// A property whose accessor uses it again (#3314), the trims of ECMA-262 and the strings of code units
/// (#3315), console output and random numbers (#3316) in Visual Basic .NET: compiled by Roslyn with the
/// options of the project, every warning an error, for every language version and framework.
/// </summary>
[TestFixture]
public sealed class VbNetHostTests {

  private static readonly IrLocal _text = new("text", IrType.String);
  private static readonly IrLocal _units = new("units", IrType.Array(IrType.U16));
  private static readonly IrLocal _start = new("start", IrType.I32);
  private static readonly IrLocal _count = new("count", IrType.I32);

  private static IrFunction Gives(string name, IrExpr value, params IrLocal[] parameters)
    => new(name, true, value.Type, [.. parameters], [], new IrBlock([new IrReturn(value)]));

  private static IrFunction Runs(string name, IrExpr effect, params IrLocal[] parameters)
    => new(name, true, IrType.Void, [.. parameters], [], new IrBlock([new IrExprStmt(effect)]));

  private static IrIntrinsic Trim(IrIntrinsicOp op) => new(op, IrType.String, [new IrLocalRef(_text), StringOperations.Set(WhitespaceSet.Ecma)]);

  private static IrModule Texts { get; } = new("Texts", [
    Gives("Both", Trim(IrIntrinsicOp.StrTrim), _text),
    Gives("AtStart", Trim(IrIntrinsicOp.StrTrimStart), _text),
    Gives("AtEnd", Trim(IrIntrinsicOp.StrTrimEnd), _text),
    Gives("Whole", new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnits, IrType.String, [new IrLocalRef(_units)]), _units),
    Gives("Range", new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnits, IrType.String, [new IrLocalRef(_units), new IrLocalRef(_start), new IrLocalRef(_count)]), _units, _start, _count)
  ]);

  private static IrModule Hosted { get; } = new("Hosted", [
    Runs("Say", IrHost.Of(IrHostOp.WriteOutput, new IrLocalRef(_text)), _text),
    Runs("Warn", IrHost.Of(IrHostOp.WriteError, new IrLocalRef(_text)), _text),
    Gives("Draw", IrHost.Of(IrHostOp.Random)),
    new("Bytes", true, IrType.Array(IrType.U8), [_count], [], new IrBlock([new IrReturn(IrHost.Of(IrHostOp.SecureRandomBytes, new IrLocalRef(_count)))]))
  ]);

  /// <summary>Setters and getters that use their own property, and ones that use another.</summary>
  private const string Accessors = """
    class Sized {
      constructor() { this._size = 0; this._left = 0; this.last = 0; }
      /** @returns {int32} */
      get size() { return this._size; }
      /** @param {int32} value */
      set size(value) {
        if (value < 0) { this.size = 0; throw new Error("negative"); }
        if (value < 8) { this.size = 8; return; }
        this.last = this.size;
        this._size = value;
      }
      /** @returns {int32} */
      get left() {
        if (this._left > 0) { this._left = this._left - 1; return this.left; }
        return this._left + this._size;
      }
      /** @param {int32} value */
      set left(value) { this._left = value; }
    }
    /** @param {int32} value @returns {int32} */
    export function sizeOf(value) { const s = new Sized(); s.size = value; return s.size; }
    /** @param {int32} value @returns {int32} */
    export function lastOf(value) { const s = new Sized(); s.size = 20; s.size = value; return s.last; }
    /** @param {int32} value @returns {int32} */
    export function leftOf(value) { const s = new Sized(); s.size = 9; s.left = value; return s.left; }
    """;

  /// <summary>A setter that overrides one of its base class and sets its own property again.</summary>
  private const string Overriding = """
    class Base {
      constructor() { this._size = 1; }
      /** @returns {int32} */
      get size() { return this._size; }
      /** @param {int32} value */
      set size(value) { this._size = value; }
    }
    class Padded extends Base {
      constructor() { super(); }
      /** @returns {int32} */
      get size() { return this._size; }
      /** @param {int32} value */
      set size(value) {
        if (value < 8) { this.size = 8; return; }
        this._size = value;
      }
    }
    /** @param {int32} value @returns {int32} */
    export function sizeOf(value) { const s = new Padded(); s.size = value; return s.size; }
    """;

  private static IrModule Imported(string source) {
    var imported = JavaScriptFrontend.Import("script.mjs", source);
    return imported.Module ?? throw new InvalidOperationException(string.Join("\n", imported.Diagnostics));
  }

  private static string Written(IrModule module, VisualBasicProfile? profile = null) {
    var translation = VbNetFixtures.Translate(module, profile);
    Assert.That(translation.Problems, Is.Empty, string.Join("\n", translation.Problems));
    return translation.Source!;
  }

  private static Assembly Built(IrModule module, bool removeIntegerChecks = true)
    => VbNetFixtures.Load(Written(module, VisualBasicProfile.VbNetLatest with { RemoveIntegerChecks = removeIntegerChecks }), null, removeIntegerChecks);

  private static object? Called(Assembly assembly, string name, params object?[] arguments) => VbNetFixtures.Procedure(assembly, name).Invoke(null, arguments);

  /// <summary>#3314, test design 1 to 3 and 5: the setter stops at 8, the getter counts down to 0.</summary>
  [TestCase("sizeOf", 3, 8)]
  [TestCase("sizeOf", 7, 8)]
  [TestCase("sizeOf", 8, 8)]
  [TestCase("sizeOf", 12, 12)]
  [TestCase("lastOf", 3, 20)]
  [TestCase("leftOf", 3, 9)]
  [TestCase("leftOf", 0, 9)]
  public void AnAccessorThatUsesItsOwnProperty_GivesWhatTheSourceGives(string function, int value, int expected)
    => Assert.That(Called(Built(Imported(Accessors)), function, value), Is.EqualTo(expected));

  /// <summary>#3314, test design 6.</summary>
  [Test]
  public void ASetterThatSetsAgainAndThrows_Throws()
    => Assert.That(() => Called(Built(Imported(Accessors)), "sizeOf", -1), Throws.InnerException.With.Message.EqualTo("negative"));

  /// <summary>#3314, test design 4: the class of the accessor is named, not the one that declares the property first.</summary>
  [TestCase(3, 8)]
  [TestCase(12, 12)]
  public void ASetterThatOverridesOne_SetsItsOwnPropertyAgain(int value, int expected) {
    var module = Imported(Overriding);
    Assert.That(Written(module), Does.Contain("DirectCast(Me, Padded).size = 8"));
    Assert.That(Called(Built(module), "sizeOf", value), Is.EqualTo(expected));
  }

  /// <summary>#3314, test design 5: only the accessor that is the one called casts <c>Me</c>.</summary>
  [Test]
  public void AnotherAccessor_KeepsMe() {
    var source = Written(Imported(Accessors));
    Assert.Multiple(() => {
      Assert.That(Regex.Count(source, @"DirectCast\(Me, Sized\)\.size = "), Is.EqualTo(2), source);
      Assert.That(Regex.Count(source, @"DirectCast\(Me, Sized\)\.left"), Is.EqualTo(1), source);
      Assert.That(source, Does.Contain("Me.last = Me.size\n"));
    });
  }

  /// <summary>Standard streams of a byte per character (#3977): the helper's bytes, nothing for a null text, and an exception above 255.</summary>
  [Test]
  public void ByteStreams_AreAByteForACharacter() {
    var module = Hosted with { StandardStreams = IrTextEncoding.Latin1 };
    Assert.That(Written(module), Does.Contain("PlyWriteBytes(").And.Not.Contain("UTF8"));
    var write = Built(module).GetTypes().SelectMany(type => type.GetMethods(BindingFlags.Static | BindingFlags.NonPublic)).Single(method => method.Name == "PlyWriteBytes");
    using var stream = new MemoryStream();
    write.Invoke(null, [stream, "\u007F\u0080\u00C9\u00FF"]);
    write.Invoke(null, [stream, null]);
    Assert.That(() => write.Invoke(null, [stream, "A\u0100"]), Throws.InnerException.InstanceOf<System.Text.EncoderFallbackException>());
    Assert.That(stream.ToArray(), Is.EqualTo(new byte[] { 0x7F, 0x80, 0xC9, 0xFF }));
  }

  /// <summary>#3315, test design 1 to 3: the texts written out.</summary>
  [TestCase(" a b ", "a b", "a b ", " a b")]
  [TestCase("a", "a", "a", "a")]
  [TestCase("  ", "", "", "")]
  [TestCase("", "", "", "")]
  [TestCase("\uFEFFa b\u2029", "a b", "a b\u2029", "\uFEFFa b")]
  [TestCase("\u0085a", "\u0085a", "\u0085a", "\u0085a")]
  public void ATrim_TakesTheWhiteSpaceOfEcma262(string text, string both, string atStart, string atEnd) {
    var assembly = Built(Texts);
    Assert.That(new[] { "Both", "AtStart", "AtEnd" }.Select(name => Called(assembly, name, text)), Is.EqualTo(new[] { both, atStart, atEnd }));
  }

  /// <summary>#3315, test design 3: ECMA-262 §12.2 and §12.3 name 25 code units.</summary>
  [Test]
  public void ATrim_TakesExactlyTheCodeUnitsOfTheStandard() {
    ushort[] standard = [0x9, 0xA, 0xB, 0xC, 0xD, 0x20, 0xA0, 0x1680, 0x2000, 0x2001, 0x2002, 0x2003, 0x2004, 0x2005, 0x2006, 0x2007, 0x2008, 0x2009, 0x200A, 0x2028, 0x2029, 0x202F, 0x205F, 0x3000, 0xFEFF];
    var trim = VbNetFixtures.Procedure(Built(Texts), "Both").CreateDelegate<Func<string, string>>();
    Assert.That(Enumerable.Range(0, 65536).Where(unit => trim($"{(char)unit}x{(char)unit}") == "x"), Is.EqualTo(standard.Select(unit => (int)unit)));
  }

  private static ushort[] Units(string text) => [.. text.Select(unit => (ushort)unit)];

  /// <summary>Ranges of texts, made when the test runs: an attribute keeps its strings in UTF-8, which has no lone surrogate.</summary>
  private static IEnumerable<TestCaseData> Ranges() => new[] { ("h\u00E9\uD83D\uDE00\uD800", 0, 5), ("h\u00E9\uD83D\uDE00\uD800", 1, 3), ("abc", 3, 0), ("abc", 0, 0), ("", 0, 0) }
    .Select((range, index) => new TestCaseData(range.Item1, range.Item2, range.Item3).SetArgDisplayNames(index.ToString(System.Globalization.CultureInfo.InvariantCulture)));

  /// <summary>#3315, test design 4 and 5.</summary>
  [TestCaseSource(nameof(Ranges))]
  public void CodeUnits_AreTheString(string text, int start, int count) {
    foreach (var removed in new[] { true, false }) {
      var assembly = Built(Texts, removed);
      Assert.That(Called(assembly, "Whole", Units(text)), Is.EqualTo(text));
      Assert.That(Called(assembly, "Range", Units(text), start, count), Is.EqualTo(text.Substring(start, count)));
    }
  }

  /// <summary>#3315, test design 6.</summary>
  [TestCase(-1, 1)]
  [TestCase(0, -1)]
  [TestCase(0, 4)]
  [TestCase(2, 2)]
  [TestCase(4, 0)]
  [TestCase(int.MaxValue, 1)]
  [TestCase(1, int.MaxValue)]
  [TestCase(0, int.MinValue)]
  public void ARangeOutsideTheArray_Throws(int start, int count) {
    foreach (var removed in new[] { true, false })
      Assert.That(() => Called(Built(Texts, removed), "Range", Units("abc"), start, count), Throws.InnerException.TypeOf<IndexOutOfRangeException>());
  }

  /// <summary>#3315, test design 7.</summary>
  [Test]
  public void NoStringAndNoArray_Throw([Values("Both", "AtStart", "AtEnd", "Whole")] string name)
    => Assert.That(() => Called(Built(Texts), name, [null]), Throws.InnerException.TypeOf<NullReferenceException>());

  private static IEnumerable<TestCaseData> Utf8Texts() => new (string?, string)[] { ("a\n", "61 0A"), ("", ""), (null, ""), ("\u00E9\u20AC\uD83D\uDE00", "C3 A9 E2 82 AC F0 9F 98 80"), ("\uD800x", "EF BF BD 78") }
    .Select(row => new TestCaseData(row.Item1, row.Item2).SetArgDisplayNames(row.Item2));

  /// <summary>#3316, test design 1 to 3: the bytes RFC 3629 gives, on a stream in place of the console's.</summary>
  [TestCaseSource(nameof(Utf8Texts))]
  public void AText_IsWrittenInUtf8WithoutAMark(string? text, string bytes) {
    using var stream = new MemoryStream();
    var write = VbNetFixtures.Procedure(Built(Hosted), "Say").DeclaringType!.GetMethod("PlyWrite", BindingFlags.NonPublic | BindingFlags.Static)!;
    write.Invoke(null, [stream, text]);
    Assert.That(BitConverter.ToString(stream.ToArray()).Replace('-', ' '), Is.EqualTo(bytes));
  }

  /// <summary>#3316, test design 1: each operation names its stream, which the module opens once.</summary>
  [Test]
  public void EachStream_IsAFieldOfTheModule() {
    var source = Written(Hosted);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("Private ReadOnly Output As System.IO.Stream = System.Console.OpenStandardOutput()\n").And.Contain("PlyWrite(Output, text)"));
      Assert.That(source, Does.Contain("Private ReadOnly ErrorOutput As System.IO.Stream = System.Console.OpenStandardError()\n").And.Contain("PlyWrite(ErrorOutput, text)"));
      Assert.That(source, Does.Contain("Private ReadOnly Generator As System.Random = New System.Random()\n").And.Contain("Return PlyRandom(Generator)"));
      Assert.That(source, Does.Contain("Private ReadOnly SecureGenerator As System.Security.Cryptography.RandomNumberGenerator = System.Security.Cryptography.RandomNumberGenerator.Create()\n").And.Contain("Return PlySecureBytes(SecureGenerator, count)"));
      Assert.That(Written(new("M", [Hosted.Functions[0]])), Does.Contain("Output As").And.Not.Contain("ErrorOutput").And.Not.Contain("Generator"));
      Assert.That(Written(Texts), Does.Not.Contain("System.Console").And.Contain("text.Trim(WhiteSpace)").And.Contain("text.TrimStart(WhiteSpace)").And.Contain("text.TrimEnd(WhiteSpace)"));
      Assert.That(Regex.Count(Written(Texts), "WhiteSpace As Char\\(\\)"), Is.EqualTo(1));
    });
  }

  /// <summary>#3316, test design 4.</summary>
  [Test]
  public void ARandomNumber_IsDrawnFromZeroToOne() {
    var draw = VbNetFixtures.Procedure(Built(Hosted), "Draw").CreateDelegate<Func<double>>();
    var drawn = Enumerable.Range(0, 1000).Select(_ => draw()).ToList();
    Assert.That(drawn, Has.All.GreaterThanOrEqualTo(0.0).And.All.LessThan(1.0));
    Assert.That(drawn.Distinct().Count(), Is.GreaterThan(990));
  }

  /// <summary>#3346, test design 1 and 2: a new array of as many bytes as asked for.</summary>
  [TestCase(0)]
  [TestCase(1)]
  [TestCase(32)]
  public void SecureBytes_AreAsManyAsAsked(int count) {
    var built = Built(Hosted);
    var (first, second) = ((byte[])Called(built, "Bytes", count)!, (byte[])Called(built, "Bytes", count)!);
    Assert.That((first.Length, second.Length), Is.EqualTo((count, count)));
    Assert.That(first, Is.Not.SameAs(second));
    if (count > 1)
      Assert.That(first, Is.Not.EqualTo(second));
  }

  /// <summary>#3346, test design 3.</summary>
  [Test]
  public void SecureBytes_OfANegativeCount_Throw([Values(-1, int.MinValue)] int count, [Values] bool removeIntegerChecks)
    => Assert.That(() => Called(Built(Hosted, removeIntegerChecks), "Bytes", count), Throws.InnerException.TypeOf<OverflowException>());

  /// <summary>#3316, test design 5.</summary>
  [TestCase("vbnet/vb16.9")]
  [TestCase("vbnet/vb9/net2.0")]
  public void AnOperationWithoutAForm_IsRefusedByName(string profile) {
    var module = new IrModule("M", [Gives("F", IrHost.Of(IrHostOp.Environment, new IrLocalRef(_text)), _text)]);
    Assert.That(VisualBasicEmitter.Check(module, VisualBasicProfile.Parse(profile)).Select(problem => problem.ToString()), Has.One.Contains("PLY2657").And.Contains("'Environment'"));
  }

  /// <summary>#3316, test design 6, and the initial value of a global: a class with members of the fields' names, and a trim before any procedure runs.</summary>
  [Test]
  public void AMemberWithTheNameOfAField_StaysApart() {
    var source = Written(Imported("""
      class Report {
        constructor() { this.Output = 1; this.WhiteSpace = 2; this.Generator = 3; }
        /** @param {string} text @returns {float64} */
        say(text) { console.log(""); return text.trim().length + this.Output + this.WhiteSpace + this.Generator + Math.floor(Math.random()); }
      }
      /** @param {string} text @returns {float64} */
      export function Said(text) { const r = new Report(); return r.say(text); }
      """));
    Assert.That(Called(VbNetFixtures.Load(source), "Said", " abc "), Is.EqualTo(9.0), source);
    var global = new IrGlobal("known", IrType.String, new IrIntrinsic(IrIntrinsicOp.StrTrim, IrType.String, [new IrStrConst(" a "), StringOperations.Set(WhitespaceSet.Ecma)]));
    var module = new IrModule("M", [Gives("F", new IrGlobalRef(global))]) { Globals = [global] };
    Assert.That(Called(VbNetFixtures.Load(VisualBasicEmitter.Emit(module, VisualBasicProfile.VbNetLatest)[0].Content), "F"), Is.EqualTo("a"));
  }

  /// <summary>Every language version for .NET 10, and every framework in the last version.</summary>
  private static IEnumerable<string> Profiles() => VisualBasicProfile.NetAll.Select(profile => profile.Name)
    .Concat(VisualBasicFramework.All.Where(framework => framework != VisualBasicFramework.Default).Select(framework => "vbnet/vb16.9/" + framework.Name));

  /// <summary>#3314, test design 7, #3315, 8, and #3316, 7: against the reference assemblies of each framework, without a warning.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void EveryProfile_CompilesAll(string name) {
    foreach (var module in new[] { new("M", [.. Texts.Functions, .. Hosted.Functions]), Imported(Accessors), Imported(Overriding) })
      foreach (var removed in new[] { true, false }) {
        var profile = VisualBasicProfile.Parse(name) with { RemoveIntegerChecks = removed };
        Assert.That(VbNetFixtures.Complaints(Written(module, profile), profile, ReferenceAssemblies.Of(profile.Framework!.Name), removed), Is.Empty);
      }
  }

}
