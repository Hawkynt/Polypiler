using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Verification.Runners;

namespace Polypiler.Tests.Verification.Runners;

/// <summary>The minitest report of the Ruby runner (#733), on output minitest 5.25.4 printed.</summary>
[TestFixture]
public sealed class MinitestReportParserTests {

  private const string Package = """
    Run options: --seed 6582

    # Running:

    F..

    Finished in 0.337665s, 8.8846 runs/s, 8.8846 assertions/s.

      1) Failure:
    TestAdd#test_wrong [test/test_add.rb:8]:
    Expected: 6
      Actual: 5

    3 runs, 3 assertions, 1 failures, 0 errors, 0 skips

    """;

  private const string Verbose = """
    Finished in 0.203475s, 19.6584 runs/s, 9.8292 assertions/s.

      1) Skipped:
    TestX#test_skip [mt/test_x.rb:4]:
    later

      2) Error:
    TestX#test_boom:
    RuntimeError: boom
        mt/test_x.rb:3:in 'TestX#test_boom'

      3) Failure:
    TestX#test_fail [mt/test_x.rb:5]:
    nope

    4 runs, 2 assertions, 1 failures, 1 errors, 1 skips
    """;

  [Test]
  public void TheFixturePackage_HasTwoPassedAndTheWrongTestNamed() {
    var report = MinitestReportParser.Parse(Package)!;

    Assert.That((report.Total, report.Passed, report.Failed, report.Skipped), Is.EqualTo((3, 2, 1, 0)));
    Assert.That(report.Failures.Select(failure => (failure.Name, failure.Message)), Is.EqualTo(new[] { ("TestAdd#test_wrong", "Expected: 6\n  Actual: 5") }));
  }

  [Test]
  public void AnErrorAndASkip_CountAsFailed_WithTheirBlocks() {
    var report = MinitestReportParser.Parse(Verbose)!;

    Assert.That((report.Total, report.Passed, report.Failed, report.Skipped), Is.EqualTo((4, 1, 3, 1)));
    Assert.That(report.Failures.Select(failure => failure.Name), Is.EqualTo(new[] { "TestX#test_skip", "TestX#test_boom", "TestX#test_fail" }));
    Assert.That(report.Failures[1].Message, Does.StartWith("RuntimeError: boom"));
  }

  [Test]
  public void ASkipMinitestDoesNotName_IsStillAFailure() {
    var report = MinitestReportParser.Parse("S\n\n1 runs, 0 assertions, 0 failures, 0 errors, 1 skips\n\nYou have skipped tests. Run with --verbose for details.\n")!;

    Assert.That((report.Total, report.Passed, report.Failed, report.Skipped), Is.EqualTo((1, 0, 1, 1)));
    Assert.That(report.Failures.Single().Name, Is.EqualTo("test 1"));
  }

  [TestCase("")]
  [TestCase("ruby: cannot load such file -- minitest/autorun (LoadError)")]
  [TestCase("3 runs, 3 assertions")]
  public void OutputWithoutASummary_IsNoReport(string output) => Assert.That(MinitestReportParser.Parse(output), Is.Null);

  [Test]
  public void ANullOutput_IsRefused() => Assert.Throws<System.ArgumentNullException>(() => MinitestReportParser.Parse(null!));

}
