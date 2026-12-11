using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Helpers.Support;
using Polypiler.Tests.String;

namespace Polypiler.Tests.Helpers;

/// <summary>
/// The string helpers of the library (#1358, <c>Strings.cs</c>) and <see cref="StringLibrary"/>, which
/// says which node calls which: every function of <see cref="StringModules"/> legalized with the library
/// alone computes in the interpreter what the operation computes, traps included, for every input.
/// </summary>
[TestFixture]
public sealed class StringLibraryTests {

  private static readonly IrModule _legalized = LibraryLegalization.Lower(StringModules.Operations, () => HelperHarness.Library, StringLibrary.Call);

  /// <summary>The functions whose operation the library has a helper for.</summary>
  private static readonly string[] _helped = [
    "FromCodeUnits", "FromAllCodeUnits", "ToCodeUnits", "Repeat", "LastIndexOf", "LastIndexOfAll", "LastIndexOfUnit",
    "StartsWithUnit", "EndsWithUnit", "ReplaceFirst", "Split", "SplitUnit", "SplitUnitLimit",
    "TrimNet", "TrimStartNet", "TrimEndNet", "TrimEcma", "TrimStartEcma", "TrimEndEcma", "PadStart", "PadEnd", "CodePointAt"
  ];

  private static bool CallsALibraryFunction(IrModule module, string function)
    => module.Functions.Single(candidate => candidate.Name == function).Body.Statements.SelectMany(IrTree.Nodes).OfType<IrCall>()
      .Any(call => module.Implementations.Any(pair => pair.Function == call.Function));

  /// <summary>Equivalence and boundaries: each helper against the operation, on the inputs of the string tests (empty strings, positions -1, 0, the length and past it, lone surrogates).</summary>
  [TestCaseSource(nameof(Helped))]
  public void AHelper_ComputesWhatTheOperationComputes(string function) {
    Assert.That(CallsALibraryFunction(_legalized, function), Is.True, "the operation became the call of its helper");
    var mismatches = new List<string>();
    foreach (var arguments in StringModules.Calls(function)) {
      var expected = Outcome(() => IrInterpreter.Call(StringModules.Operations, function, arguments));
      var actual = Outcome(() => IrInterpreter.Call(_legalized, function, arguments));
      if (expected != actual)
        mismatches.Add($"{function}({string.Join(", ", arguments.Select(PrototypeFixture.Show))}): {actual}, the operation {expected}");
    }

    Assert.That(mismatches, Is.Empty);
  }

  private static IEnumerable<string> Helped() => _helped;

  /// <summary>
  /// The value a call returned, or the class of the exception it ended with: the operation traps, the
  /// helper throws the exception class of that trap, and both end the run with the same class.
  /// </summary>
  private static string Outcome(System.Func<object?> call) {
    try {
      return Polypiler.Tests.String.CSharpStringEmissionTests.Shown(call());
    } catch (IrException exception) {
      return "throws " + exception.Class.Name;
    }
  }

  /// <summary>Equivalence: the forms every target writes itself call no helper.</summary>
  [TestCase("Length")]
  [TestCase("Substring")]
  [TestCase("IndexOf")]
  [TestCase("LastIndexOfUnitAll")]
  [TestCase("RepeatUnit")]
  [TestCase("Join")]
  [TestCase("NextCodePoint")]
  public void AnOperationEveryTargetHas_StaysItself(string function) => Assert.That(CallsALibraryFunction(_legalized, function), Is.False);

  /// <summary>Exception path: a node that is no operation of the library, and no calls.</summary>
  [Test]
  public void Call_KeepsWhatItHasNoHelperFor() {
    Assert.That(() => StringLibrary.Call(new IrConst(IrType.I32, 1), null!), Throws.ArgumentNullException);
    var trim = new IrIntrinsic(IrIntrinsicOp.StrTrim, IrType.String, [new IrStrConst(" a "), new IrConst(IrType.I32, 7)]);
    LibraryRewrite probe = (node, calls) => {
      Assert.That(StringLibrary.Call(new IrConst(IrType.I32, 1), calls), Is.Null);
      Assert.That(StringLibrary.Call(new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.I32), []), calls), Is.Null);
      Assert.That(StringLibrary.Call(trim, calls), Is.Null, "a trim of no known set");
      var chars = new IrLocal("chars", IrType.Array(IrType.U16.As(IrLogicalType.Char)));
      Assert.That(StringLibrary.Call(new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnits, IrType.String, [new IrLocalRef(chars)]), calls), Is.Null, "an array of C#'s char is the target's own");
      return null;
    };
    LibraryLegalization.Lower(StringModules.Operations, () => HelperHarness.Library, probe);
  }

  /// <summary>The helpers are MIT, as their file says.</summary>
  [Test]
  public void TheHelpers_ComeFromTheirFile() {
    Assert.That(HelperOperationSources.Origin(nameof(HelperOperations.StringSplit)), Is.EqualTo(("Polypiler.Core.IR/Helpers/Operations/Strings.cs", "MIT")));
    Assert.That(HelperOperationSources.Notices([nameof(HelperOperations.StringSplit)]), Is.Empty);
  }

  /// <summary>Boundary: the helpers run as .NET code agree with the operations of the interpreter on the edges.</summary>
  [TestCase("abcabc", "bc", 6, 4)]
  [TestCase("abcabc", "bc", 3, 1)]
  [TestCase("abc", "", 3, 3)]
  [TestCase("", "", 0, 0)]
  [TestCase("abc", "abcd", 3, -1)]
  public void LastIndexOf_AsDotNetCode(string text, string needle, int from, int expected)
    => Assert.That(HelperOperations.StringLastIndexOf(text, needle, from), Is.EqualTo(expected));

  [TestCase("a,b,,c", ",", -1, new[] { "a", "b", "", "c" })]
  [TestCase("a,b,,c", ",", 2, new[] { "a", "b" })]
  [TestCase("abc", "", -1, new[] { "a", "b", "c" })]
  [TestCase("abc", "", 0, new string[0])]
  [TestCase("", ",", -1, new[] { "" })]
  public void Split_AsDotNetCode(string text, string separator, int limit, string[] expected)
    => Assert.That(HelperOperations.StringSplit(text, separator, limit), Is.EqualTo(expected));

}
