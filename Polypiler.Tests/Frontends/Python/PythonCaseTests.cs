using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Frontends.Python.Semantics;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Python;

/// <summary>
/// <c>str.lower</c>, <c>upper</c> and <c>casefold</c> (#1835) beyond the fixture: the tables against
/// what CPython 3.14 maps every code point to, the tables a module declares for the helpers it calls,
/// and the calls the import refuses.
/// </summary>
[TestFixture]
public sealed class PythonCaseTests {

  private static string Run(string body)
    => PythonOutcome.Interpreted(PythonSnippet.Module($"def f(n: int) -> str:\n    return {body}\n"), new PythonCall("f", [0L]), PythonOutcome.ShowPython);

  [TestCase("'ΟΔΟΣ ΣΑ'.lower() + 'ß'.upper() + 'ẞ'.casefold()", "str 'οδος σαSSss'")]
  [TestCase("''.lower() + ''.upper() + ''.casefold()", "str ''")]
  [TestCase("'Σ'.lower() + 'Σ'.casefold() + 'ς'.upper() + 'ς'.casefold()", "str 'σσΣσ'")]
  [TestCase("'ᏸ'.upper() + 'ꭰ'.casefold() + 'Ꭰ'.casefold()", "str 'ᏰᎠᎠ'")]
  [TestCase("str(n).lower() + 'İ'.lower()", "str '0i̇'")]
  public void TheMappings_AreCPythons(string body, string expected) => Assert.That(Run(body), Is.EqualTo(expected));

  [TestCase("def f(s: str) -> str:\n    return s.lower(1)\n", "error PLY1802: 'lower() with 1 arguments, which raises TypeError,' is not supported")]
  [TestCase("def f(s: str) -> str:\n    return s.upper(x=1)\n", "error PLY1802: 'upper() with the keyword argument x' is not supported")]
  [TestCase("def f(b: bytes) -> bytes:\n    return b.lower()\n", "error PLY1822: string operation 'lower' is not supported")]
  public void CallsOutsideTheSubset_AreRefused(string source, string diagnostic)
    => Assert.That(PythonSnippet.Refusals(source), Has.Some.Contains(diagnostic));

  [TestCase("s", new string[0])]
  [TestCase("s.lower()", new[] { "PlyPyLowerKeys", "PlyPyLowerValues", "PlyPyCasedRanges", "PlyPyCaseIgnorableRanges" })]
  [TestCase("s.upper()", new[] { "PlyPyUpperKeys", "PlyPyUpperValues" })]
  [TestCase("s.casefold()", new[] { "PlyPyFoldKeys", "PlyPyFoldValues" })]
  [TestCase("repr(s).upper()", new[] { "PlyPyNonPrintable", "PlyPyUpperKeys", "PlyPyUpperValues" })]
  public void AModule_DeclaresTheTablesItsHelpersRead(string body, string[] tables)
    => Assert.That(PythonSnippet.Module($"def f(s: str) -> str:\n    return {body}\n").Constants.Select(constant => constant.Name), Is.EqualTo(tables));

  // The lines tests/fixtures/python/case/tables.py writes, from the tables of the import.
  private static IEnumerable<string> FromTheTables() {
    static Dictionary<int, string> Mappings(IrModuleConst keys, IrModuleConst values)
      => keys.Values.Select((key, index) => (Key: (int)key, Value: values.Strings[index])).ToDictionary(pair => pair.Key, pair => pair.Value);

    static Func<int, bool> Within(IrModuleConst ranges) {
      var bounds = ranges.Values.Select(bound => (int)bound).ToArray();
      return point => Enumerable.Range(0, bounds.Length / 2).Any(index => bounds[index * 2] <= point && point <= bounds[index * 2 + 1]);
    }

    var tables = new[] {
      ("L", Mappings(PyHelpers.LowerKeys, PyHelpers.LowerValues)), ("U", Mappings(PyHelpers.UpperKeys, PyHelpers.UpperValues)), ("F", Mappings(PyHelpers.FoldKeys, PyHelpers.FoldValues))
    };
    var (cased, ignorable) = (Within(PyHelpers.CasedRanges), Within(PyHelpers.CaseIgnorableRanges));
    for (var point = 0; point < 0x110000; ++point) {
      foreach (var (tag, mappings) in tables)
        if (mappings.TryGetValue(point, out var mapped))
          yield return $"{tag} {point:X} {string.Join(",", Points(mapped).Select(each => each.ToString("X", CultureInfo.InvariantCulture)))}";

      var (isCased, isIgnorable) = (cased(point), ignorable(point));
      var bits = $"{(isCased && !isIgnorable ? 1 : 0)}{(isCased || isIgnorable ? 1 : 0)}{(isIgnorable || !isCased ? 1 : 0)}";
      if (bits != "001")
        yield return $"S {point:X} {bits}";
    }
  }

  private static IEnumerable<int> Points(string text) {
    for (var index = 0; index < text.Length; index += char.IsSurrogatePair(text, index) ? 2 : 1)
      yield return char.ConvertToUtf32(text, index);
  }

  [Test, Category("EndToEnd")]
  public void TheTables_MapEveryCodePointAsCPythonDoes() {
    var start = new ProcessStartInfo(PythonOracle.Interpreter) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, StandardOutputEncoding = Encoding.UTF8 };
    foreach (var argument in new[] { "-I", "-B", "-X", "utf8", Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "python", "case", "tables.py") })
      start.ArgumentList.Add(argument);

    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEndAsync();
    var errors = process.StandardError.ReadToEndAsync();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, errors.Result);
    var cpython = output.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToList();
    // CPython 3.14 carries the UCD 16.0.0 of the tables; an older interpreter maps the code points of its own version.
    if (cpython[0] != "V 16.0.0")
      Assert.Ignore($"{PythonOracle.Interpreter} carries the UCD {cpython[0][2..]}, the tables 16.0.0 as CPython 3.14 does; POLYPILER_PYTHON names a CPython 3.14.");

    cpython.RemoveAt(0);
    var ours = FromTheTables().ToList();
    Assert.That(ours.Except(cpython).Concat(cpython.Except(ours)).Take(20), Is.Empty, $"{ours.Count} lines of the tables, {cpython.Count} of CPython");
  }

}
