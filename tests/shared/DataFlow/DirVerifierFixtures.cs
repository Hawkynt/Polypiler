using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Polypiler.Core.DataFlow;
using Polypiler.Core.DataFlow.Verification;
using Polypiler.Prototype.Testing;

namespace Polypiler.DataFlow.Testing;

/// <summary>
/// The fixtures of the DIR verifier (#130): <c>tests/fixtures/dataflow/verifier/{valid,invalid}/*.dir</c>, each
/// with an LLVM IR twin <c>*.ll</c> whose phis are the block parameters, and the reading of what LLVM's
/// <c>print&lt;domtree&gt;</c> prints.
/// </summary>
public static partial class DirVerifierFixtures {

  /// <summary>The folder of a verdict, <c>valid</c> or <c>invalid</c>.</summary>
  /// <param name="verdict">The verdict.</param>
  /// <returns>The absolute path.</returns>
  public static string Folder(string verdict) => Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "dataflow", "verifier", verdict);

  /// <summary>The names of the fixtures of a verdict, without extension, in order.</summary>
  /// <param name="verdict">The verdict.</param>
  /// <returns>The names.</returns>
  public static IEnumerable<string> Names(string verdict)
    => Directory.GetFiles(Folder(verdict), "*.dir").Select(path => Path.GetFileNameWithoutExtension(path)!).Order(StringComparer.Ordinal);

  /// <summary>A fixture as a module: one function per <c>fn</c>.</summary>
  /// <param name="verdict">The verdict.</param>
  /// <param name="name">The name of the fixture.</param>
  /// <returns>The module.</returns>
  public static DirModule Module(string verdict, string name) {
    var text = File.ReadAllText(Path.Combine(Folder(verdict), name + ".dir")).ReplaceLineEndings("\n");
    return new DirModule(name, text.Split("\n\nfn ").Select((part, index) => DirText.Parse(index == 0 ? part : "fn " + part)));
  }

  /// <summary>Verifies every function of a fixture against the signatures of its module.</summary>
  /// <param name="verdict">The verdict.</param>
  /// <param name="name">The name of the fixture.</param>
  /// <returns>What the verifier found.</returns>
  public static DirVerification Verify(string verdict, string name) {
    var module = Module(verdict, name);
    return DirVerifier.Verify(module.Functions, DirModuleContext.Of(module));
  }

  /// <summary>
  /// The immediate dominators LLVM prints, function by function: each line <c>[depth] %block …</c> of the
  /// inorder tree hangs under the closest line above it one level shallower. The root maps to the empty name.
  /// </summary>
  /// <param name="output">The output of <c>opt -passes='print&lt;domtree&gt;' -disable-output</c>.</param>
  /// <returns>For each function, each block the entry reaches mapped to its immediate dominator.</returns>
  public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> ParseDominatorTrees(string output) {
    var trees = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
    Dictionary<string, string>? current = null;
    var path = new List<string>();
    foreach (var line in output.ReplaceLineEndings("\n").Split('\n')) {
      if (FunctionLine().Match(line) is { Success: true } function) {
        trees[function.Groups[1].Value] = current = new Dictionary<string, string>(StringComparer.Ordinal);
        path.Clear();
      } else if (current is not null && NodeLine().Match(line) is { Success: true } node) {
        var depth = int.Parse(node.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        path.RemoveRange(depth - 1, path.Count - (depth - 1));
        current[node.Groups[2].Value] = depth == 1 ? "" : path[^1];
        path.Add(node.Groups[2].Value);
      }
    }

    return trees;
  }

  /// <summary>The immediate dominators <see cref="Core.DataFlow.Analysis.DominatorTree"/> computes, in the same form.</summary>
  /// <param name="function">The function.</param>
  /// <returns>Each block the entry reaches mapped to the name of its immediate dominator; the entry to the empty name.</returns>
  public static IReadOnlyDictionary<string, string> DominatorsOf(DirFunction function) {
    var tree = Core.DataFlow.Analysis.DominatorTree.Compute(function);
    return function.Blocks.Where(tree.IsReachable).ToDictionary(
      block => function.NameOf(block)!,
      block => tree.ImmediateDominatorOf(block) is { } dominator ? function.NameOf(dominator)! : "",
      StringComparer.Ordinal);
  }

  [GeneratedRegex(@"^DominatorTree for function: (\S+)$")]
  private static partial Regex FunctionLine();

  [GeneratedRegex(@"^\s*\[(\d+)\] %(\S+) ")]
  private static partial Regex NodeLine();

}
