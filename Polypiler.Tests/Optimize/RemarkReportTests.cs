using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;

namespace Polypiler.Tests.Optimize;

/// <summary>The remarks of the optimizer as <c>--explain-opt</c> prints them and as <c>--remarks</c> writes them (#1998).</summary>
[TestFixture]
public sealed class RemarkReportTests {

  private static readonly IrModule _module = new("M", [], []);

  private static OptimizationResult Result(params RewriteRemark[] remarks) => new(_module, [
    new RuleApplication("O0100", "rotate from a shift pair", "F", "1"),
    new RuleApplication("O0121", "wrapping absolute value from a sign mask or a selection", "G", "1")
  ]) { Remarks = remarks };

  private static readonly AppliedRemark _rotate = new("O0100", new("F", "1"), null);
  private static readonly RefusedRemark _blocked = new("O0100", new("H", "2"), RefusalReason.Effects, "operand may trap or have effects");
  private static readonly AppliedRemark _abs = new("O0121", new("G", "1"), "smt-bitvector", "Abs.i32[wrap] from compare-select");

  [Test]
  public void NoRemarks_NoLines() {
    Assert.That(RemarkReport.Lines(Result()), Is.Empty);
    Assert.That(RemarkReport.Json([]), Is.EqualTo("{\n  \"schemaVersion\": 1,\n  \"remarks\": []\n}\n"));
  }

  /// <summary>The rules in the order they first remarked, each rule's remarks together.</summary>
  [Test]
  public void Lines_AreGroupedByRule() => Assert.That(RemarkReport.Lines(Result(_rotate, _abs, _blocked)), Is.EqualTo(new[] {
    "O0100 rotate from a shift pair: 'F' statement 1",
    "O0100 not applied (effects): 'H' statement 2: operand may trap or have effects",
    "O0121 wrapping absolute value from a sign mask or a selection: 'G' statement 1",
    "O0121 applied: Abs.i32[wrap] from compare-select [proof: smt-bitvector]"
  }));

  [Test]
  public void Json_HoldsEveryRemark_GroupedByRule() => Assert.That(RemarkReport.Json([_rotate, _abs, _blocked]), Is.EqualTo("""
    {
      "schemaVersion": 1,
      "remarks": [
        {
          "rule": "O0100",
          "function": "F",
          "statement": "1",
          "status": "applied"
        },
        {
          "rule": "O0100",
          "function": "H",
          "statement": "2",
          "status": "refused",
          "reason": "effects",
          "detail": "operand may trap or have effects"
        },
        {
          "rule": "O0121",
          "function": "G",
          "statement": "1",
          "status": "applied",
          "proof": "smt-bitvector",
          "detail": "Abs.i32[wrap] from compare-select"
        }
      ]
    }

    """.Replace("\r\n", "\n")));

  [Test]
  public void AnAppliedRemark_ShowsWhatItsProofShowed()
    => Assert.That(_abs.ToString(), Is.EqualTo("O0121 applied: 'G' statement 1: Abs.i32[wrap] from compare-select [proof: smt-bitvector]"));

}
