using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Cost;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Prototype;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Optimize;

/// <summary>
/// The steps of <c>tests/features/optimize/opt-equality-saturation.feature</c> (#2229): a C# method
/// imported and optimized at <c>--opt default</c> with the cost model of a test profile, its returned
/// expression in the notation of the feature, and the hash of whole optimized modules. The Cipher
/// prototype fixtures are the checksum and hash fixtures of <c>tests/fixtures/prototype</c>, the family
/// the Cipher project's checksums cover: Adler-32, CRC-32, FNV-1a, xxHash32, SipHash-2-4 and RC4.
/// </summary>
[Binding, Scope(Feature = "O0602 equality saturation")]
public sealed class EqualitySaturationSteps(PrototypeScenario scenario) {

  private static readonly string[] _cipher = ["Adler32.cs", "Crc32.cs", "Fnv1a.cs", "bits/XxHash32.cs", "bits/SipHash24.cs", "classes/Rc4.cs"];

  private IrModule? _optimized;
  private readonly List<string> _fixtures = [];
  private readonly Dictionary<string, HashSet<string>> _hashes = new(StringComparer.Ordinal);

  private static CostModel Profile(string name)
    => new(TargetCostProfile.Parse(File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "optimize", "cost", name + ".yaml")), name + ".yaml"));

  private static IrModule Imported(string name, string text) {
    var imported = CSharpFrontend.Import(name, text);
    Assert.That(imported.Diagnostics, Is.Empty, () => string.Join("\n", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    return imported.Module!;
  }

  private static IrModule Optimized(IrModule module, string profile, OptimizationLevel level)
    => Optimizer.Run(module, new OptimizerOptions { Level = level, Costs = Profile(profile) }).Module;

  [When("^it is optimized for the test profile (narrow|wide) with --opt (none|default)$")]
  public void OptimizedWith(string profile, string level)
    => this._optimized = Optimized(Imported(scenario.Source, File.ReadAllText(scenario.Workspace.Resolve(scenario.Source))), profile, level == "none" ? OptimizationLevel.None : OptimizationLevel.Default);

  [When("^it is optimized for (narrow|wide)$")]
  public void OptimizedFor(string profile) => this.OptimizedWith(profile, "default");

  [Then("^(\\w+) returns (.+)$")]
  public void Returns(string function, string form) => Assert.That(SaturationNotation.Of(this.Returned(function)), Is.EqualTo(form));

  [Then("^(\\w+) still holds MulChecked$")]
  public void HoldsMulChecked(string function)
    => Assert.That(Returns(this.Function(function).Body).SelectMany(result => IrTree.Nodes(result.Value!)).OfType<IrBinary>().Select(binary => binary.Op),
      Has.Member(IrBinaryOp.MultiplyChecked).And.No.Member(IrBinaryOp.ShiftLeft));

  [Given("^the Cipher prototype fixtures$")]
  public void CipherFixtures() => this._fixtures.AddRange(_cipher);

  [When("^they are optimized (\\d+) times$")]
  public void OptimizedTimes(int times) {
    foreach (var fixture in this._fixtures) {
      var text = File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "prototype", fixture));
      var hashes = this._hashes[fixture] = new(StringComparer.Ordinal);
      for (var run = 0; run < times; ++run)
        hashes.Add(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ModuleNotation.Of(Optimized(Imported(Path.GetFileName(fixture), text), "narrow", OptimizationLevel.Default))))));
    }
  }

  [Then("^the SHA-256 of every output has one value per fixture$")]
  public void OneHashEach() {
    Assert.That(this._hashes.Keys, Is.EquivalentTo(this._fixtures));
    foreach (var (fixture, hashes) in this._hashes)
      Assert.That(hashes, Has.Count.EqualTo(1), fixture);
  }

  private IrFunction Function(string name) {
    Assert.That(this._optimized, Is.Not.Null);
    return IrAlternatives.Chosen(this._optimized!.Functions.Single(function => function.Name == name || function.Name.EndsWith("." + name, StringComparison.Ordinal)));
  }

  private IrExpr Returned(string name) => Returns(this.Function(name).Body).Single().Value!;

  private static IEnumerable<IrReturn> Returns(IrBlock block)
    => block.Statements.SelectMany(statement => statement is IrReturn result ? [result] : IrTree.Blocks(statement).SelectMany(Returns));

}

/// <summary>An expression in the notation of the feature: <c>Sub(Shl(x, 4), x)</c>.</summary>
public static class SaturationNotation {

  /// <summary>The expression, its alternatives as their chosen part.</summary>
  public static string Of(IrExpr expression) => IrAlternatives.Chosen(expression) switch {
    IrConst constant => constant.Type.IsSigned ? constant.Value.ToString(CultureInfo.InvariantCulture) : unchecked((ulong)constant.Value).ToString(CultureInfo.InvariantCulture),
    IrLocalRef reference => reference.Local.Name,
    IrBinary binary => $"{Name(binary.Op)}({Of(binary.Left)}, {Of(binary.Right)})",
    IrUnary unary => $"{unary.Op}({Of(unary.Operand)})",
    IrConvert conversion => $"({conversion.Type}){Of(conversion.Operand)}",
    var other => $"{other.GetType().Name}({string.Join(", ", IrTree.Operands(other).Select(Of))})"
  };

  private static string Name(IrBinaryOp op) => op switch {
    IrBinaryOp.Subtract => "Sub",
    IrBinaryOp.Multiply => "Mul",
    IrBinaryOp.MultiplyChecked => "MulChecked",
    IrBinaryOp.ShiftLeft => "Shl",
    IrBinaryOp.ShiftRight => "Shr",
    IrBinaryOp.ShiftRightLogical => "ShrLogical",
    var other => other.ToString()
  };

}

/// <summary>A module as text for a hash: every function's statements and expressions, in order.</summary>
public static class ModuleNotation {

  /// <summary>The text of a module, its alternatives as their chosen part.</summary>
  public static string Of(IrModule module) {
    var text = new StringBuilder();
    foreach (var function in module.Functions) {
      text.Append(function.Name).Append('(').Append(string.Join(", ", function.Parameters.Select(parameter => parameter.Name))).AppendLine(")");
      Block(IrAlternatives.Chosen(function).Body, 1, text);
    }

    return text.ToString();
  }

  private static void Block(IrBlock block, int depth, StringBuilder text) {
    foreach (var statement in block.Statements) {
      text.Append(' ', depth * 2).Append(statement.GetType().Name);
      foreach (var expression in IrTree.Expressions(statement))
        text.Append(' ').Append(SaturationNotation.Of(expression));
      text.AppendLine();
      foreach (var inner in IrTree.Blocks(statement))
        Block(inner, depth + 1, text);
    }
  }

}
