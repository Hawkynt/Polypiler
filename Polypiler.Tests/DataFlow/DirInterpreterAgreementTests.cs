using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.DataFlow;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.DataFlow;

/// <summary>
/// Row 6 of #2207: every function of every DIR fixture of <c>tests/fixtures/dataflow</c> gives, for every
/// argument vector, the outcome of <see cref="IrInterpreter"/> on the hand-written tree equivalent: the
/// C# file beside the fixture, imported. An outcome is the result and the arrays after the call, or the trap.
/// </summary>
[TestFixture]
public sealed class DirInterpreterAgreementTests {

  /// <summary>The operation families, one fixture each.</summary>
  public static readonly string[] Families = ["loop", "integer", "compare", "unary", "convert", "float", "call", "array", "switch"];

  private static readonly int[] _i32 = [0, 1, -1, 7, -7, int.MinValue, int.MaxValue];

  private static readonly (int, int)[] _i32Pairs = [(7, 2), (-7, 2), (7, -2), (int.MinValue, -1), (5, 0), (int.MaxValue, 1), (int.MinValue, 1), (1, 33), (-1, 31), (65536, 65536)];

  private static readonly (long, long)[] _i64Pairs = [(7, 2), (-7, 2), (long.MinValue, -1), (5, 0), (long.MaxValue, 1), (1, 65), (-1, 63), (1L << 32, 1L << 32)];

  private static readonly (uint, uint)[] _u32Pairs = [(7, 2), (uint.MaxValue, 3), (5, 0), (1, 33), (0x8000_0000, 2), (65536, 65536)];

  private static readonly long[] _i64 = [0, -1, 255, 256, -129, int.MaxValue + 1L, -(1L << 40), long.MinValue, long.MaxValue, (1L << 53) + 1];

  private static readonly (double, double)[] _f64Pairs = [(1.5, 2.0), (-0.0, 0.0), (double.NaN, 1.0), (1.0, 0.0), (-2.25, -3.5), (3e9, 1.0), (double.PositiveInfinity, double.NegativeInfinity), (-1.0, 4.0), (2.5, -0.0)];

  /// <summary>One case per function and argument vector of every family.</summary>
  public static IEnumerable<TestCaseData> Cases()
    => Families.SelectMany(family => Module(family).Functions.SelectMany(function => Vectors(family, function)
      .Select((arguments, index) => new TestCaseData(family, function.Name, arguments).SetName($"{family}.{function.Name} #{index}"))));

  [TestCaseSource(nameof(Cases))]
  public void TheDirInterpreter_AgreesWithTheTree(string family, string function, object[] arguments) {
    var tree = PrototypeFixture.Import(family + ".cs", File.ReadAllText(PathOf(family + ".cs")));
    Assert.That(DirOutcome(Module(family), function, arguments), Is.EqualTo(TreeOutcome(tree, function, arguments)));
  }

  /// <summary>The host family: what the function writes, through the same host operation of the tree.</summary>
  [Test]
  public void TheHostFamily_WritesWhatTheTreeWrites() {
    var dir = new FixedHost([], new Dictionary<string, string>());
    DirInterpreter.Run(Module("host"), "greet", ["hi "], new DirInterpreterOptions { Host = dir });

    var text = new IrLocal("s", IrType.String);
    var write = new IrExprStmt(new IrHost(IrHostOp.WriteOutput, IrType.Void, [new IrLocalRef(text)]));
    var greet = new IrFunction("greet", true, IrType.Void, [text], [], new IrBlock([write, write, new IrReturn(null)]));
    var tree = new FixedHost([], new Dictionary<string, string>());
    IrInterpreter.InstantiateHosted(new IrModule("m", [greet]), tree).Call("greet", ["hi "]);

    Assert.That(dir.Output, Is.EqualTo(tree.Output).And.EqualTo("hi hi "));
  }

  /// <summary>Every family has a fixture and a tree equivalent, and every fixture is in a family.</summary>
  [Test]
  public void EveryFixture_IsAFamily() {
    var fixtures = Directory.GetFiles(PathOf(""), "*.dir").Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal);
    Assert.That(fixtures, Is.EqualTo(Families.Append("host").Order(StringComparer.Ordinal)));
  }

  /// <summary>A fixture file as a module: one function per <c>fn</c>.</summary>
  public static DirModule Module(string family) {
    var text = File.ReadAllText(PathOf(family + ".dir")).ReplaceLineEndings("\n");
    var functions = text.Split("\n\nfn ").Select((part, index) => DirText.Parse(index == 0 ? part : "fn " + part));
    return new DirModule(family, functions);
  }

  private static string PathOf(string file) => Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "dataflow", file);

  private static string DirOutcome(DirModule module, string function, object[] arguments) {
    var fresh = Fresh(arguments);
    try {
      return PrototypeFixture.Outcome(DirInterpreter.Run(module, function, fresh), fresh);
    } catch (IrTrapException exception) {
      return PrototypeFixture.Trap(exception.Trap);
    }
  }

  private static string TreeOutcome(IrModule module, string function, object[] arguments) {
    var fresh = Fresh(arguments);
    try {
      return PrototypeFixture.Outcome(IrInterpreter.Call(module, function, fresh), fresh);
    } catch (IrTrapException exception) {
      return PrototypeFixture.Trap(exception.Trap);
    }
  }

  /// <summary>The arguments with a copy of every array, so that neither run sees what the other changed.</summary>
  private static object[] Fresh(object[] arguments) => [.. arguments.Select(argument => argument is Array array ? array.Clone() : argument)];

  /// <summary>The argument vectors of a function, by the types of its parameters.</summary>
  private static IEnumerable<object[]> Vectors(string family, DirFunction function) {
    var signature = string.Join(",", function.Parameters.Select(parameter => function.TypeOf(parameter).ToString()));
    return (family, signature) switch {
      ("loop", _) => [[-1], [0], [1], [10], [100]],
      ("call", "i64") => [[0L], [1L], [5L], [20L], [21L], [-3L]],
      ("call", _) => [[3L, 4L], [long.MaxValue, 2L], [-5L, 0L]],
      ("array", _) => [[new[] { 1, 2, 3 }, 0], [new[] { 1, 2, 3 }, 2], [new[] { 1, 2, 3 }, 3], [new[] { 1, 2, 3 }, -1]],
      ("switch", _) => [[1], [2], [3], [-3], [0], [int.MinValue]],
      (_, "i32") => _i32.Select(value => new object[] { value }),
      (_, "i64") => _i64.Select(value => new object[] { value }),
      (_, "i32,i32") => _i32Pairs.Select(pair => new object[] { pair.Item1, pair.Item2 }),
      (_, "i64,i64") => _i64Pairs.Select(pair => new object[] { pair.Item1, pair.Item2 }),
      (_, "u32,u32") => _u32Pairs.Select(pair => new object[] { pair.Item1, pair.Item2 }),
      (_, "bool,bool") => [[false, false], [false, true], [true, false], [true, true]],
      (_, "f64,f64") => _f64Pairs.Select(pair => new object[] { pair.Item1, pair.Item2 }),
      _ => throw new InvalidOperationException($"No vectors for {family}.{function.Name}({signature}).")
    };
  }

}
