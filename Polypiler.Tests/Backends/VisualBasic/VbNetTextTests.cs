using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.String;

namespace Polypiler.Tests.Backends.VisualBasic;

/// <summary>
/// The test of a regular expression as <c>Regex.IsMatch</c> (#3270) and a repeated string as
/// <c>PlyRepeat</c> (#3271) in Visual Basic .NET: compiled by Roslyn with the options of the project,
/// integer checks on and off, the patterns match what node matches and the texts are those ECMA-262
/// gives; every language version and framework compiles them without a warning.
/// </summary>
[TestFixture]
public sealed class VbNetTextTests {

  private static readonly IrLocal _text = new("text", IrType.String);

  private static IrFunction Test(string name, string pattern, string flags = "")
    => new(name, true, IrType.Bool, [_text], [], new IrBlock([new IrReturn(RegexOperations.Test(new IrLocalRef(_text), pattern, flags))]));

  /// <summary>One function <c>T&lt;row&gt;</c> per row of the table of node's answers.</summary>
  private static IrModule Table { get; } = new("Table", [.. RegularExpressionTestTests.NodeTable.Select((row, index) => Test("T" + index, row.Pattern, row.Flags))]);

  private static IrModule Repeated { get; } = Repetition();

  private static IrModule Repetition() {
    var count = new IrLocal("count", IrType.I32);
    return new("Repeated", [new IrFunction("F", true, IrType.String, [_text, count], [],
      new IrBlock([new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrRepeat, IrType.String, [new IrLocalRef(_text), new IrLocalRef(count)]))]))]);
  }

  private static VisualBasicProfile Profile(bool removeIntegerChecks) => VisualBasicProfile.VbNetLatest with { RemoveIntegerChecks = removeIntegerChecks };

  private static string Written(IrModule module, VisualBasicProfile? profile = null) {
    var translation = VbNetFixtures.Translate(module, profile);
    Assert.That(translation.Problems, Is.Empty, string.Join("\n", translation.Problems));
    return translation.Source!;
  }

  private static Assembly Built(IrModule module, bool removeIntegerChecks = true) => VbNetFixtures.Load(Written(module, Profile(removeIntegerChecks)), null, removeIntegerChecks);

  private static object? Called(Assembly assembly, string name, params object?[] arguments) => VbNetFixtures.Procedure(assembly, name).Invoke(null, arguments);

  /// <summary>#3270, test design 1 and 4: every pattern of the table on every subject.</summary>
  [Test]
  public void APattern_MatchesWhatNodeMatches([Values] bool removeIntegerChecks) {
    var assembly = Built(Table, removeIntegerChecks);
    Assert.Multiple(() => {
      foreach (var (row, index) in RegularExpressionTestTests.NodeTable.Select((row, index) => (row, index)))
        Assert.That(string.Concat(RegularExpressionTestTests.NodeSubjects.Select(subject => (bool)Called(assembly, "T" + index, subject)! ? '1' : '0')), Is.EqualTo(row.Matches), $"/{row.Pattern}/{row.Flags}");
    });
  }

  /// <summary>#3270, test design 2.</summary>
  [Test]
  public void ASubjectOfNothing_Throws()
    => Assert.That(() => Called(Built(new("M", [Test("F", "a")])), "F", [null]), Throws.InnerException.TypeOf<ArgumentNullException>());

  /// <summary>#3270, test design 3: classic Visual Basic has no regular expressions.</summary>
  [Test]
  public void AClassicProfile_RefusesATest()
    => Assert.That(VisualBasicEmitter.Check(new("M", [Test("F", "a")]), VisualBasicProfile.Parse("visualbasic/vba7")).Select(problem => problem.ToString()), Has.Some.Contains("'RegexTest'"));

  /// <summary>#3270, test design 5: a field per pattern and flags, not per test.</summary>
  [Test]
  public void APattern_IsMadeOnce() {
    var source = Written(new("M", [Test("F", "^a+$"), Test("G", "^a+$"), Test("H", "^a+$", "i")]));
    Assert.That(Regex.Count(source, @"New System\.Text\.RegularExpressions\.Regex\("), Is.EqualTo(2), source);
    Assert.That(source, Does.Contain("Private ReadOnly Pattern1 As System.Text.RegularExpressions.Regex = New System.Text.RegularExpressions.Regex(\"^a+\\z\", System.Text.RegularExpressions.RegexOptions.CultureInvariant)\n")
      .And.Contain("Pattern2 As System.Text.RegularExpressions.Regex = New System.Text.RegularExpressions.Regex(\"^[Aa]+\\z\", ").And.Contain("Return Pattern1.IsMatch(text)").And.Contain("Return Pattern2.IsMatch(text)"));
  }

  /// <summary>#3270, test design 6: the initial value of a global tests a pattern no function does, before the module is used.</summary>
  [Test]
  public void AnInitialValue_TestsAPatternMadeBefore() {
    var global = new IrGlobal("known", IrType.Bool, RegexOperations.Test(new IrStrConst("0aF9"), "^[0-9A-Fa-f]*$", ""));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Bool, [], [], new IrBlock([new IrReturn(new IrGlobalRef(global))]))]) { Globals = [global] };
    Assert.That(VisualBasicEmitter.Check(module, VisualBasicProfile.VbNetLatest), Is.Empty);
    var source = VisualBasicEmitter.Emit(module, VisualBasicProfile.VbNetLatest)[0].Content;
    Assert.That(Called(VbNetFixtures.Load(source), "F"), Is.True, source);
    Assert.That(source.IndexOf("Pattern1 As", StringComparison.Ordinal), Is.LessThan(source.IndexOf("known As", StringComparison.OrdinalIgnoreCase)), source);
  }

  /// <summary>#3270, test design 6 and 7: a method of a class whose field has the name of the pattern's, and an export that has it.</summary>
  [Test]
  public void AName_TheModuleOrAClassHas_StaysApart() {
    var imported = JavaScriptFrontend.Import("script.mjs", """
      class Reader {
        constructor(n) { this.Pattern2 = n; }
        /** @param {string} s */
        read(s) { return /^[0-9]+$/.test(s) ? this.Pattern2 : 0; }
      }
      /** @param {string} s @returns {float64} */
      export function Pattern1(s) { const r = new Reader(5); return r.read(s) + (/b/.test(s) ? 1 : 0); }
      """);
    var source = Written(imported.Module ?? throw new InvalidOperationException(string.Join("\n", imported.Diagnostics)));
    var assembly = VbNetFixtures.Load(source);
    Assert.That(new[] { "12", "1b", "a", "" }.Select(text => Called(assembly, "Pattern1", text)), Is.EqualTo(new object[] { 5.0, 1.0, 0.0, 0.0 }), source);
  }

  /// <summary>#3271, test design 1, 4 and 6: the texts ECMA-262 gives.</summary>
  [TestCase("ab", 3, "ababab")]
  [TestCase("ab", 1, "ab")]
  [TestCase("ab", 0, "")]
  [TestCase("", 5, "")]
  [TestCase("0", 8, "00000000")]
  [TestCase("\uD83D\uDE00", 2, "\uD83D\uDE00\uD83D\uDE00")]
  public void ARepeatedString_IsTheOneOfEcma262(string text, int count, string expected) {
    Assert.That(IrInterpreter.Call(Repeated, "F", [text, count]), Is.EqualTo(expected));
    foreach (var removed in new[] { true, false })
      Assert.That(Called(Built(Repeated, removed), "F", text, count), Is.EqualTo(expected));
  }

  /// <summary>#3271, test design 2, 3 and 5: a negative count overflows as in the IR, no string has no copies, and a text longer than a string can be is none.</summary>
  [Test]
  public void ACountOrAStringWithoutAResult_Throws([Values] bool removeIntegerChecks) {
    var assembly = Built(Repeated, removeIntegerChecks);
    foreach (var count in new[] { -1, int.MinValue })
      Assert.That(() => Called(assembly, "F", "ab", count), Throws.InnerException.TypeOf<OverflowException>());
    Assert.That(() => Called(assembly, "F", null, 1), Throws.InnerException.TypeOf<NullReferenceException>());
    foreach (var count in new[] { 65536, 40000 })
      Assert.That(() => Called(assembly, "F", new string('x', 65536), count), Throws.InnerException.InstanceOf<Exception>());
  }

  /// <summary>Every language version for .NET 10, and every framework in the last version.</summary>
  private static IEnumerable<string> Profiles() => VisualBasicProfile.NetAll.Select(profile => profile.Name)
    .Concat(VisualBasicFramework.All.Where(framework => framework != VisualBasicFramework.Default).Select(framework => "vbnet/vb16.9/" + framework.Name));

  /// <summary>#3270, test design 8, and #3271, test design 7: against the reference assemblies of each framework, without a warning.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void EveryProfile_CompilesBoth(string name) {
    var module = new IrModule("M", [.. Table.Functions, .. Repeated.Functions]);
    foreach (var removed in new[] { true, false }) {
      var profile = VisualBasicProfile.Parse(name) with { RemoveIntegerChecks = removed };
      Assert.That(VbNetFixtures.Complaints(Written(module, profile), profile, ReferenceAssemblies.Of(profile.Framework!.Name), removed), Is.Empty);
    }
  }

}
