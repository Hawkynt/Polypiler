using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.IR.Interpreter;

/// <summary>
/// The interpreter's run of <c>tests/fixtures/ir/interp/Structural.cs</c> against what <c>lli</c> printed running its
/// LLVM IR twin, <c>Structural.expected.json</c> (#119). The acceptance test <c>InterpreterOracleTests</c> runs lli again.
/// </summary>
[TestFixture]
public sealed class StructuralFixtureTests {

  /// <summary>The folder of the fixtures.</summary>
  public static string Folder => Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "ir", "interp");

  private static readonly IrModule Module = PrototypeFixture.Import("Structural.cs", File.ReadAllText(Path.Combine(Folder, "Structural.cs")));

  /// <summary>The cases of the expected output: function, arguments and value as lli printed them.</summary>
  public static IEnumerable<TestCaseData> Cases() {
    using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, "Structural.expected.json")));
    foreach (var item in document.RootElement.GetProperty("cases").EnumerateArray()) {
      var arguments = item.GetProperty("arguments").EnumerateArray().Select(argument => argument.GetString()!).ToArray();
      var function = item.GetProperty("function").GetString()!;
      yield return new TestCaseData(function, arguments, item.GetProperty("value").GetString()).SetArgDisplayNames($"{function}({string.Join(", ", arguments)})");
    }
  }

  [TestCaseSource(nameof(Cases))]
  public void TheRun_AgreesWithLli(string function, string[] arguments, string expected) {
    var parameters = Module.Functions.Single(candidate => candidate.Name == function).Parameters;
    var values = arguments.Select((argument, index) => parameters[index].Type == IrType.Bool
      ? IrValue.Of(argument == "true")
      : IrValue.Of(parameters[index].Type, long.Parse(argument, CultureInfo.InvariantCulture)));
    var result = IrInterpreter.Run(Module, function, [.. values]);
    Assert.That(result.Outcome, Is.EqualTo(Outcome.Returned));
    Assert.That(result.Value!.ToString(), Is.EqualTo(expected));
  }

  [Test]
  public void EveryFunction_HasACase()
    => Assert.That(Cases().Select(data => (string)data.Arguments[0]!).Distinct().Order(), Is.EqualTo(Module.Functions.Select(function => function.Name).Order()));

}
