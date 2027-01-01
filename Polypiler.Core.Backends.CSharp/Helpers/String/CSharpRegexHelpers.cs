// SPDX-License-Identifier: MIT
namespace Polypiler.Core.Backends.CSharp;

/// <summary>
/// The helper of <c>RegexExec</c> (#1895): the first match of a canonical pattern from a start on,
/// as <c>Polypiler.Core.IR.RegexRuntime</c> computes it for the interpreter. Each backreference is
/// written as a test of its group, so that one to a group without a match matches the empty string, as
/// in ECMAScript; a group inside a repetition keeps its capture of an earlier repetition, as .NET and
/// Microsoft's VBScript keep it.
/// </summary>
public static class CSharpRegexHelpers {

  /// <summary>The first match from a start on: start and length of the match and of each group, or an empty array.</summary>
  public static CSharpHelper Exec { get; } = new("RegexExec", "int[]", "string subject, string pattern, int start", [
    "if (start < 0 || start > subject.Length) {",
    "  return new int[0];",
    "}",
    "global::System.Text.StringBuilder written = new global::System.Text.StringBuilder();",
    "bool inClass = false;",
    "for (int index = 0; index < pattern.Length; index++) {",
    "  char unit = pattern[index];",
    "  if (unit == (char)92 && index + 1 < pattern.Length) {",
    "    char next = pattern[++index];",
    "    if (!inClass && next >= 49 && next <= 57) {",
    "      written.Append(\"(?(\").Append(next).Append(\")\\\\\").Append(next).Append(\"|)\");",
    "    } else {",
    "      written.Append(unit).Append(next);",
    "    }",
    "    continue;",
    "  }",
    "  written.Append(unit);",
    "  if (inClass) {",
    "    inClass = unit != 93;",
    "  } else if (unit == 91) {",
    "    inClass = true;",
    "  }",
    "}",
    "global::System.Text.RegularExpressions.Match match = new global::System.Text.RegularExpressions.Regex(written.ToString(), global::System.Text.RegularExpressions.RegexOptions.CultureInvariant).Match(subject, start);",
    "if (!match.Success) {",
    "  return new int[0];",
    "}",
    "int[] result = new int[match.Groups.Count * 2];",
    "for (int group = 0; group < match.Groups.Count; group++) {",
    "  result[group * 2] = match.Groups[group].Success ? match.Groups[group].Index : -1;",
    "  result[group * 2 + 1] = match.Groups[group].Success ? match.Groups[group].Length : 0;",
    "}",
    "return result;"
  ]);

}
