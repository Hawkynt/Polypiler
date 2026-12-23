// SPDX-License-Identifier: MIT
using System.Collections.Generic;

namespace Polypiler.Core.Backends.JavaScript;

/// <summary>
/// The helper of the IR's dynamic type, a pair <c>[tag, payload]</c>: the payload of a tag, which
/// throws the <c>InvalidCastError</c> (a <c>TypeError</c>) where the value has another tag, as the
/// IR's <c>InvalidCast</c> trap; and those of the closed tagged unions, whose members are told apart
/// by <c>typeof</c> where they can be (<c>$unionTag</c>, the checked <c>$union</c>) and are a pair of
/// the same form otherwise, two of which <c>$unionEq</c> compares.
/// </summary>
internal static partial class JavaScriptHelpers {

  /// <summary>The names of the helpers of the dynamic type, in their order.</summary>
  private static IEnumerable<string> VariantOrder => ["$variant", "$unionTag", "$union", "$unionEq"];

  /// <summary>The text of a helper of the dynamic type, the same at every level; <see langword="null"/> for any other name.</summary>
  private static string? VariantSource(string name) => name switch {
    "$variant" => Lines("function $variant(value, tag) {", "  if (value[0] !== tag) throw new InvalidCastError(\"invalid cast\");", "  return value[1];", "}"),
    "$unionTag" => Lines("function $unionTag(value, kinds) {", "  return kinds.indexOf(typeof value);", "}"),
    "$union" => Lines("function $union(value, kinds, member) {", "  if (typeof value !== kinds[member]) throw new InvalidCastError(\"invalid cast\");", "  return value;", "}"),
    "$unionEq" => Lines("function $unionEq(left, right) {", "  return left[0] === right[0] && left[1] === right[1];", "}"),
    _ => null
  };

}
