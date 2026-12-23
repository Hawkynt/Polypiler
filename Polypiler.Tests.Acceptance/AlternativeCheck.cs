using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Acceptance;

/// <summary>Runs both parts of every alternative the interpreter meets during the test run and fails on a difference (ADR 0400).</summary>
[SetUpFixture]
public sealed class AlternativeCheck {

  [OneTimeSetUp]
  public void On() => IrInterpreter.CheckAlternatives = true;

}
