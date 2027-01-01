using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Polypiler.Tooling.Ci;

/// <summary>The tier a selection of layers is made for.</summary>
public enum CiTier {

  /// <summary>The full battery of the merge train and of a release: every <c>always</c> layer and every layer a changed path matches.</summary>
  Full,

  /// <summary>The push tier of <c>smoke.yml</c>: every layer whose <see cref="CiLayer.Push"/> selects it (<see cref="CiLayer.SelectsOnPush"/>).</summary>
  Push

}

/// <summary>
/// The layers a change has to run. In the full tier: every layer that runs <c>always</c>, and every layer
/// one of whose globs matches a changed path, so the result is never empty while a layer runs always. In
/// the push tier: the layers <see cref="CiLayer.SelectsOnPush"/> names, which may be none.
/// </summary>
public static class CiMatrix {

  /// <summary>The names of the layers to run in a tier, sorted.</summary>
  /// <param name="layers">The layers of the repository.</param>
  /// <param name="changed">The changed paths, relative to the repository root; blank lines are ignored.</param>
  /// <param name="all">Whether to run every layer whatever changed.</param>
  /// <param name="tier">The tier.</param>
  /// <returns>The names, in ordinal order.</returns>
  public static IReadOnlyList<string> Select(IEnumerable<CiLayer> layers, IEnumerable<string> changed, bool all, CiTier tier) {
    ArgumentNullException.ThrowIfNull(layers);
    ArgumentNullException.ThrowIfNull(changed);
    var paths = Paths(changed);
    return [.. layers.Where(layer => all || Selects(layer, paths, tier)).Select(layer => layer.Name).Order(StringComparer.Ordinal)];
  }

  /// <summary>
  /// A Markdown table with one row per changed path: the layers it selects in the full tier, the
  /// <c>always</c> layers left out, and in the push tier, the <see cref="CiPush.Always"/> layers left out.
  /// The last row names the layers of the whole change in each tier, the <c>always</c> ones included.
  /// </summary>
  /// <param name="layers">The layers of the repository.</param>
  /// <param name="changed">The changed paths, relative to the repository root; blank lines are ignored.</param>
  /// <returns>The table, each line ended by <c>\n</c>.</returns>
  public static string Explain(IEnumerable<CiLayer> layers, IEnumerable<string> changed) {
    ArgumentNullException.ThrowIfNull(layers);
    ArgumentNullException.ThrowIfNull(changed);
    var all = layers.OrderBy(layer => layer.Name, StringComparer.Ordinal).ToArray();
    var paths = Paths(changed);
    var text = new StringBuilder("| Path | Full tier | Push tier |\n| --- | --- | --- |\n");
    foreach (var path in paths) {
      var full = all.Where(layer => !layer.Always && layer.Matches(path)).Select(layer => layer.Name);
      var push = all.Where(layer => layer.Push is CiPush.Paths or CiPush.Focus && layer.Matches(path)).Select(layer => layer.Name);
      text.Append($"| `{path}` | {Names(full)} | {Names(push)} |\n");
    }

    text.Append($"| **the change** | {Names(Select(all, paths, false, CiTier.Full))} | {Names(Select(all, paths, false, CiTier.Push))} |\n");
    return text.ToString();
  }

  /// <summary>The names as one line of JSON, for a <c>matrix</c> of GitHub Actions: <c>["core","rust"]</c>.</summary>
  /// <param name="names">The names.</param>
  /// <returns>The JSON array.</returns>
  public static string Json(IReadOnlyList<string> names) => JsonSerializer.Serialize(names);

  private static string[] Paths(IEnumerable<string> changed) => [.. changed.Select(path => path.Trim()).Where(path => path.Length > 0)];

  private static bool Selects(CiLayer layer, string[] paths, CiTier tier) => tier == CiTier.Push ? layer.SelectsOnPush(paths) : layer.Always || paths.Any(layer.Selects);

  private static string Names(IEnumerable<string> names) {
    var list = string.Join(", ", names);
    return list.Length == 0 ? "-" : list;
  }

}
