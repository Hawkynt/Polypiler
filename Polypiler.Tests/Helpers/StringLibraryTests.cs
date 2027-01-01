using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Passes;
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

  private static readonly IrModule _checked = LibraryLegalization.Lower(StringModules.Operations, () => HelperHarness.Library, StringLibrary.Checked);

  private static IEnumerable<string> Functions() => StringModules.Operations.Functions.Where(function => function.IsPublic).Select(function => function.Name);

  /// <summary>
  /// Equivalence and boundaries of the checked helpers (#1358): every function of the string tests,
  /// legalized with everything <see cref="StringLibrary.Checked"/> takes - the code unit at an index, the
  /// ranges, the searches from a position, the comparison - computes what the operation computes, or
  /// ends with the same exception class, on every input; the helpers' unchecked operations included.
  /// </summary>
  [TestCaseSource(nameof(Functions))]
  public void ACheckedHelper_ComputesWhatTheOperationComputes(string function) {
    Assert.That(IrVerifier.Verify(_checked), Is.Empty);
    var mismatches = new List<string>();
    foreach (var arguments in StringModules.Calls(function)) {
      var expected = Outcome(() => IrInterpreter.Call(StringModules.Operations, function, arguments));
      var actual = Outcome(() => IrInterpreter.Call(_checked, function, arguments));
      if (expected != actual)
        mismatches.Add($"{function}({string.Join(", ", arguments.Select(PrototypeFixture.Show))}): {actual}, the operation {expected}");
    }

    Assert.That(mismatches, Is.Empty);
  }

  /// <summary>What <see cref="StringLibrary.Checked"/> takes that <see cref="StringLibrary.Call"/> leaves to the target.</summary>
  [TestCase("CodeUnitAt")]
  [TestCase("Substring")]
  [TestCase("SubstringFrom")]
  [TestCase("IndexOf")]
  [TestCase("Compare")]
  [TestCase("StartsWith")]
  [TestCase("ReplaceAll")]
  [TestCase("NextCodePoint")]
  public void Checked_TakesTheChecksATargetWithoutTrapsNeeds(string function) {
    Assert.That(StringModules.Operations.Functions.Any(candidate => candidate.Name == function), Is.True, $"the string tests have {function}");
    Assert.That(CallsALibraryFunction(_checked, function), Is.True);
  }

  /// <summary>
  /// Exception path (#1358): the unchecked operations stand only where the helpers of the library do. A
  /// module of program code that holds one is refused; the same function bound as a helper is accepted,
  /// and the types of each are checked as those of any operation.
  /// </summary>
  [Test]
  public void TheUncheckedOperations_StandOnlyInTheLibrary() {
    var text = new IrLocal("s", IrType.String);
    var index = new IrLocal("i", IrType.I32);
    IrModule Module(IrIntrinsic body, bool library) => new("M", [new IrFunction("F", true, body.Type, [text, index], [], new IrBlock([new IrReturn(body)]))]) {
      Implementations = library ? [("F", "F")] : []
    };
    var unit = new IrIntrinsic(IrIntrinsicOp.UnitAtUnchecked, IrType.U16, [new IrLocalRef(text), new IrLocalRef(index)]);
    Assert.That(IrVerifier.Verify(Module(unit, false)).Select(diagnostic => diagnostic.Message), Has.One.Contains("stands only in the helpers of the library"));
    Assert.That(IrVerifier.Verify(Module(unit, true)), Is.Empty);
    Assert.That(IrInterpreter.Call(Module(unit, true), "F", ["abc", 1]), Is.EqualTo((long)'b'));
    var range = new IrIntrinsic(IrIntrinsicOp.SubstringUnchecked, IrType.String, [new IrLocalRef(text), new IrLocalRef(index), new IrLocalRef(index)]);
    Assert.That(IrInterpreter.Call(Module(range, true), "F", ["abcd", 1]), Is.EqualTo("b"));
    var search = new IrIntrinsic(IrIntrinsicOp.IndexOfUnchecked, IrType.I32, [new IrLocalRef(text), new IrStrConst("c"), new IrLocalRef(index)]);
    Assert.That(IrInterpreter.Call(Module(search, true), "F", ["abcabc", 3]), Is.EqualTo(5L));
    var wrong = new IrIntrinsic(IrIntrinsicOp.UnitAtUnchecked, IrType.I32, [new IrLocalRef(text), new IrLocalRef(index)]);
    Assert.That(IrVerifier.Verify(Module(wrong, true)), Is.Not.Empty, "a node of the wrong type");
    Assert.That(UncheckedStringOperations.Operations, Is.EquivalentTo(new[] { IrIntrinsicOp.UnitAtUnchecked, IrIntrinsicOp.SubstringUnchecked, IrIntrinsicOp.IndexOfUnchecked }));
    Assert.That(UncheckedStringOperations.IsUnchecked(IrIntrinsicOp.StrCodeUnitAt), Is.False);
    Assert.That(() => UncheckedStringOperations.Problem(null!, Module(unit, true)), Throws.ArgumentNullException);
    Assert.That(() => UncheckedStringOperations.Problem(unit, null!), Throws.ArgumentNullException);
  }

  /// <summary>
  /// Regression (#1358, train run 48958799033): a checked helper inlined at its every call and then
  /// removed leaves its unchecked operation, behind its check, in program code; the module records the
  /// copy in <see cref="IrModule.Inlined"/>, and the verifier accepts it there - after every pass of the
  /// pipeline, as the CLI runs it, and in a module that only records the copy.
  /// </summary>
  [Test]
  public void AnInlinedHelper_LeavesItsUncheckedOperationAccepted() {
    var module = StringModules.Operations with { Functions = [.. StringModules.Operations.Functions.Where(function => function.Name == "CodeUnitAt")] };
    var legalized = LibraryLegalization.Lower(module, () => HelperHarness.Library, StringLibrary.Checked);
    var optimized = IrPassPipeline.Default.Run(legalized, new OptimizerOptions { Verify = true }).Module;
    Assert.That(optimized.Implementations, Is.Empty, "the helper is gone");
    Assert.That(optimized.Inlined, Does.Contain("StringUnitAt"));
    Assert.That(optimized.Functions.Single().Body.Statements.SelectMany(IrTree.Nodes).OfType<IrIntrinsic>().Select(node => node.Op), Does.Contain(IrIntrinsicOp.UnitAtUnchecked));
    Assert.That(IrVerifier.Verify(optimized), Is.Empty);
    foreach (var arguments in StringModules.Calls("CodeUnitAt"))
      Assert.That(Outcome(() => IrInterpreter.Call(optimized, "CodeUnitAt", arguments)), Is.EqualTo(Outcome(() => IrInterpreter.Call(module, "CodeUnitAt", arguments))));
    Assert.That(IrVerifier.Verify(optimized with { Inlined = [] }), Is.Not.Empty, "without the record it is program code");
  }

  /// <summary>The library itself carries its helpers, so the unchecked operations in them pass the verifier.</summary>
  [Test]
  public void TheLibrary_ImplementsEveryFunctionItDeclares() {
    var library = HelperHarness.Library;
    Assert.That(library.Implementations.Select(pair => pair.Function), Is.EquivalentTo(library.Functions.Select(function => function.Name)));
    Assert.That(IrVerifier.Verify(library), Is.Empty);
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
