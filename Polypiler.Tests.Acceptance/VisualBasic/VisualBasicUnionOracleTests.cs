using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Core.Verification.Runners;
using Polypiler.Core.Verification.Running;
using Polypiler.Tests.Acceptance.Infra;
using static Polypiler.Tests.Verification.Running.Support.RunnerTesting;

namespace Polypiler.Tests.Acceptance.VisualBasic;

/// <summary>
/// The closed tagged unions in classic Visual Basic (#1604, step 2) against the oracle, LibreOffice
/// Basic in VBA mode (ADR 2600): every call of the cases a <c>Variant</c> holds prints what the IR
/// interpreter computes, a payload of another member run-time error 13. A function is called by
/// its Visual Basic name: <c>Text</c>, a name of Visual Basic, is <c>Text_</c>.
/// </summary>
[TestFixture, Layer("visualbasic")]
public sealed class VisualBasicUnionOracleTests {

  [TestCaseSource(typeof(VisualBasicProfile), nameof(VisualBasicProfile.All))]
  [RequiresToolchain(VisualBasicRunner.Toolchain)]
  public async Task TheCases_PrintWhatTheInterpreterComputes(VisualBasicProfile profile) {
    var module = UnionCases.ScalarModule();
    var source = VisualBasicEmitter.Emit(module, profile).Single().Content;
    var calls = UnionCases.Calls().Where(call => UnionCases.ScalarFunctions.Contains(call.Function)).ToList();
    var cases = calls.Select(call => new VisualBasicCase($"{VisualBasicNaming.Valid(call.Function, "Function")}({string.Join(", ", call.Arguments)})")).ToList();
    var execution = await new VisualBasicRunner(new CrossLanguageRunner(Host, Toolchains)).ExecuteAsync(new Dictionary<string, string> { ["Unions"] = source }, cases);
    Assert.That(execution.Diagnostics, Is.Empty, string.Join("\n", execution.Diagnostics.Select(diagnostic => $"{diagnostic}: {diagnostic.Cause}")));
    var expected = calls.Select(call => Interpreted(module, call.Function, call.Arguments)).ToList();
    Assert.That(execution.Outcomes!.Select(outcome => outcome.ToString()), Is.EqualTo(expected), source);
  }

  /// <summary>What the interpreter computes, as the driver prints it: the value as <c>CStr</c> writes it, or <c>!13</c> for an invalid cast.</summary>
  private static string Interpreted(IrModule module, string function, int[] arguments) {
    try {
      return IrInterpreter.Call(module, function, [.. arguments.Cast<object>()]) switch {
        bool flag => flag ? "True" : "False",
        var value => Convert.ToString(value, CultureInfo.InvariantCulture)!
      };
    } catch (IrTrapException exception) when (exception.Trap == IrTrap.InvalidCast) {
      return "!13";
    }
  }

}
