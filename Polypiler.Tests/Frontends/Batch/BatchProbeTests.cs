using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Batch;

/// <summary>
/// The probe corpus of the Batch grammar: every command form, chain separator, expansion slot and
/// refusal the hand-written parser decides on, against the outcome recorded from it before the
/// migration (#1644). The fixtures (<see cref="BatchGrammarTests"/>) pin the whole-script shapes;
/// the probes pin the decisions a fixture would hold too thin - and every message, exactly.
/// </summary>
[TestFixture]
public sealed class BatchProbeTests {

  private static readonly string Golden = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "batch", "golden", "probes.golden");

  private const string _p = "setlocal EnableExtensions DisableDelayedExpansion\n";

  /// <summary>The probe sources: the preamble rule first, then the command forms, then every refusal class.</summary>
  internal static IReadOnlyList<string> Sources { get; } = [
    "setlocal EnableExtensions\nset A=1\nexit /b 0\n",
    "echo off\nsetlocal EnableExtensions DisableDelayedExpansion\n",
    "setlocal EnableExtensions EnableDelayedExpansion\n",
    "@echo off\nsetlocal EnableExtensions EnableDelayedExpansion\nset B=2\nset A=%B%\nexit /b %A%\n",
    _p + "set A=5\nexit /b %A%\n",
    _p + "set B=0\nset \"A=%B%\"\nexit /b %A%\n",
    _p + "set /a \"N=0\"\nset /a \"N=N+1*2\"\nexit /b %N%\n",
    _p + "set A=1 & set B=2\nexit /b %B%\n",
    _p + "set A=1\nset B=0 && set A=%A%\nexit /b %A%\n",
    _p + "set A=5\nif %A% EQU 5 goto L\n:L\nexit /b %A%\n",
    _p + "if 3 NEQ 4 goto :eof\nexit /b 0\n",
    _p + "exit /b\n",
    _p + "set A=3\nexit /b %A%\n",
    _p + "call :Sub 1 2\nexit /b 0\n:Sub\nset X=%1\nexit /b %X%\n",
    _p + "set /a \"total=0\"\nfor /l %%I in (5,-2,1) do set /a \"total=total+%%I\"\nexit /b %total%\n",
    "setlocal EnableExtensions EnableDelayedExpansion\nset /a \"n=1\"\nset /a \"t=0\"\nfor /l %%I in (1,1,2) do (\n  set /a \"n=n+%%I\"\n  set /a \"t=t+10*!n!+%n%\"\n)\nexit /b %t%\n",
    _p + "setlocal DisableDelayedExpansion\nendlocal\nexit /b 0\n",
    _p + "set A=1\n:Top\nset /a \"A=A+1\"\nif %A% LSS 3 goto Top\nexit /b %A%\n",
    _p + "goto End\nset A=1\n:End\nexit /b 0\n",
    "setlocal EnableExtensions EnableDelayedExpansion\nset A=1\nset /a \"B=!A!\"\nexit /b %B%\n",
    _p + "call :A\n:A\ncall :B\n:B\nexit /b 0\n",
    _p + "call :S\n:S\nsetlocal EnableExtensions EnableDelayedExpansion\nendlocal\nexit /b 0\n",
    _p + ":dup\n:dup\nexit /b 0\n",
    _p + "goto nowhere\n",
    _p + ":bad label\nexit /b 0\n",
    _p + "set A=1\n",
    _p + "set /a N=1\nexit /b 0\n",
    _p + "echo hello\nexit /b 0\n",
    _p + "set ERRORLEVEL=5\nexit /b 0\n",
    _p + "set A=%1\nexit /b 0\n",
    _p + "set A=05\nexit /b 0\n",
    _p + "&& set A=1\n",
    _p + "set A=1 &\n",
    _p + "set A=1 & & set B=2\n",
    _p + "call :Nope\n",
    _p + ":R\ncall :R\n",
    _p + "call :S 1 2 3 4 5 6 7 8 9 10\n:S\nexit /b 0\n",
    _p + "call :S %V%\n:S\nexit /b 0\n",
    _p + "for /L %%I in (1,1,%N%) do set /a \"S=1\"\n",
    _p + "for /L %%I in (1,0,5) do set /a \"S=1\"\n",
    _p + "for /L %%I in (2147483647,1,2147483647) do set /a \"S=1\"\n",
    _p + "for /L %%I in (-2147483648,1,-2147483646) do set /a \"S=%%I\"\n",
    _p + "for /L %%I in (1,1,3) do (\necho x\n)\n",
    _p + "for /L %%I in (1,1,3) do (\n)\n",
    _p + "for /L %%I in (1,1,3) do (\nset /a \"S=1\"\n",
    _p + "for /L %%I in (1,1,3) do (\nset /a \"A=1\" && set /a \"A=2\"\n)\n",
    _p + "set /a \"A=1+*2\"\nexit /b 0\n",
    _p + "set /a \"A=(1+2\"\nexit /b 0\n",
    _p + "set /a \"A=\"\nexit /b 0\n",
    _p + "set /a \"A=%%I\"\nexit /b 0\n",
    _p + "set /a \"A=99999999999\"\nexit /b 0\n",
  ];

  /// <summary>A probe: the source and the outcome the parser gives it, as the golden holds them.</summary>
  /// <param name="Source">The source.</param>
  /// <param name="Outcome">The IR text, or the diagnostics.</param>
  public sealed record Probe(string Source, string Outcome) {

    /// <summary>The first telling line of the source, so the test names the probe without printing its whole text.</summary>
    public override string ToString() {
      var first = this.Source.Split('\n').FirstOrDefault(line => line.Length > 0) ?? "";
      return first.Length > 60 ? first[..60] + "…" : first;
    }

  }

  /// <summary>The probes, read from the golden: the pairs of <c>@@@ source</c> and <c>@@@ outcome</c> sections.</summary>
  private static IEnumerable<Probe> Probes() {
    var lines = File.ReadAllLines(Golden);
    var index = 0;
    while (index < lines.Length) {
      var source = ReadSection(lines, index + 1, out var after, "@@@ source");
      var outcome = ReadSection(lines, after + 1, out after, "@@@ outcome");
      yield return new Probe(source, outcome);
      index = after;
    }
  }

  private static string ReadSection(string[] lines, int from, out int next, string marker) {
    Assert.That(lines[from - 1], Is.EqualTo(marker), $"section at line {from}");
    var text = new StringBuilder();
    var index = from;
    for (; index < lines.Length && !lines[index].StartsWith("@@@", StringComparison.Ordinal); ++index)
      text.Append(lines[index]).Append('\n');

    next = index;
    return text.ToString();
  }

  /// <summary>Scenario: every probe lifts, or refuses, as recorded.</summary>
  [TestCaseSource(nameof(Probes))]
  public void EveryProbe_ReadsAsRecorded(Probe probe)
    => Assert.That(BatchOutcomeText.Of("probe.bat", probe.Source), Is.EqualTo(probe.Outcome));

  /// <summary>The corpus holds every probe the migration recorded: none empty, the pairs complete.</summary>
  [Test]
  public void TheCorpus_IsComplete()
    => Assert.That(Probes().ToList(), Has.Count.EqualTo(Sources.Count).And.All.Property("Outcome").Not.Empty);

  /// <summary>Writes <c>probes.golden</c> from the frontend of now; run by hand, never by the suite.</summary>
  [Test, Explicit("records the probe golden")]
  public void Record() {
    var text = new StringBuilder();
    foreach (var source in Sources) {
      text.Append("@@@ source\n").Append(source);
      text.Append("@@@ outcome\n").Append(BatchOutcomeText.Of("probe.bat", source));
    }

    Directory.CreateDirectory(Path.GetDirectoryName(Golden)!);
    File.WriteAllText(Golden, text.ToString());
  }

}
