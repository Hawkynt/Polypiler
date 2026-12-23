using System.Collections.Concurrent;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;

namespace Polypiler.Tests;

/// <summary>
/// Fails the test run when the check of a rule of the product throws anywhere in it (#1998): the
/// pipeline refuses such a rule and goes on, so nothing else would notice. Rules that the tests
/// declare to throw on purpose live in this assembly and are left alone.
/// </summary>
[SetUpFixture]
public sealed class RuleFailureGuard {

  private static readonly ConcurrentQueue<string> _failures = new();

  [OneTimeSetUp]
  public void Watch() => Optimizer.RuleFailed += Record;

  [OneTimeTearDown]
  public void Check() {
    Optimizer.RuleFailed -= Record;
    Assert.That(_failures, Is.Empty, "the check of a rule threw during the test run");
  }

  private static void Record(IrRule rule, RefusedRemark remark) {
    if (rule.GetType().Assembly != typeof(RuleFailureGuard).Assembly)
      _failures.Enqueue(remark.ToString());
  }

}
