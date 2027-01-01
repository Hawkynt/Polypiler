using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace Polypiler.Core.Verification.Runners;

/// <summary>
/// Reads the legacy XML reports the JUnit Platform console launcher writes with
/// <c>--reports-dir</c> (<c>TEST-junit-jupiter.xml</c> and one per further engine): a
/// <c>testcase</c> per test, failed with a <c>failure</c> or <c>error</c> child, skipped with a
/// <c>skipped</c> one. A test is named by its display name, the last part of the
/// <c>display-name:</c> line the launcher writes into the test's <c>system-out</c>
/// (<c>JUnit Jupiter &gt; CalcTest &gt; fails on purpose</c>), and by its <c>name</c> attribute where
/// that line is missing.
/// </summary>
public static class JUnitReportParser {

  private const string DisplayNamePrefix = "display-name: ";

  private const string Separator = " > ";

  /// <summary>The report of every test of the files.</summary>
  /// <param name="reports">The text of each report file.</param>
  /// <returns>The counts and every failure with its display name and message.</returns>
  /// <exception cref="FormatException">A file is no XML.</exception>
  public static TestReport Parse(IEnumerable<string> reports) {
    ArgumentNullException.ThrowIfNull(reports);
    var cases = new List<XElement>();
    foreach (var report in reports) {
      try {
        cases.AddRange(XDocument.Parse(report).Descendants("testcase"));
      } catch (XmlException exception) {
        throw new FormatException($"a JUnit report is no XML: {exception.Message}", exception);
      }
    }

    var failures = new List<TestFailure>();
    var skipped = 0;
    foreach (var testCase in cases) {
      if (testCase.Element("skipped") is not null) {
        ++skipped;
        continue;
      }

      if ((testCase.Element("failure") ?? testCase.Element("error")) is { } failure)
        failures.Add(new(DisplayName(testCase), failure.Attribute("message")?.Value ?? failure.Value.Trim()));
    }

    return new(cases.Count, cases.Count - failures.Count - skipped, failures.Count, skipped, failures);
  }

  /// <summary>The display name of a test case: the last part of its <c>display-name:</c> line, else its name.</summary>
  private static string DisplayName(XElement testCase) {
    var line = (testCase.Element("system-out")?.Value ?? "").Split('\n')
      .Select(text => text.Trim()).FirstOrDefault(text => text.StartsWith(DisplayNamePrefix, StringComparison.Ordinal));
    if (line is null)
      return testCase.Attribute("name")?.Value ?? "";

    var path = line[DisplayNamePrefix.Length..];
    var last = path.LastIndexOf(Separator, StringComparison.Ordinal);
    return last < 0 ? path : path[(last + Separator.Length)..];
  }

}
