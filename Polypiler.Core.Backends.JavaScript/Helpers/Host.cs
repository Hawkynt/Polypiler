// SPDX-License-Identifier: MIT
using System.Collections.Generic;

namespace Polypiler.Core.Backends.JavaScript;

/// <summary>
/// The helpers of the host (ADR 0010) on node: the arguments after the script, a write that writes
/// nothing for a null string, an environment variable that is null when it is not set, and the platform
/// in the IR's four names.
/// </summary>
internal static partial class JavaScriptHelpers {

  /// <summary>The names of the helpers of the host, in their order.</summary>
  private static IEnumerable<string> HostOrder => ["$hostArgs", "$hostWrite", "$hostEnv", "$hostPlatform"];

  /// <summary>The text of a helper of the host, the same at every level; <see langword="null"/> for any other name.</summary>
  private static string? HostSource(string name) => name switch {
    "$hostArgs" => Lines("function $hostArgs() {", "  return process.argv.slice(2);", "}"),
    "$hostWrite" => Lines("function $hostWrite(stream, text) {", "  if (text != null) stream.write(text);", "}"),
    "$hostEnv" => Lines(
      "function $hostEnv(name) {",
      "  var value = name == null ? void 0 : process.env[name];",
      "  return value === void 0 ? null : value;",
      "}"),
    "$hostPlatform" => Lines(
      "function $hostPlatform() {",
      "  switch (process.platform) {",
      "    case \"linux\":",
      "      return \"linux\";",
      "    case \"win32\":",
      "      return \"windows\";",
      "    case \"darwin\":",
      "      return \"darwin\";",
      "    default:",
      "      return \"other\";",
      "  }",
      "}"),
    _ => null
  };

}
