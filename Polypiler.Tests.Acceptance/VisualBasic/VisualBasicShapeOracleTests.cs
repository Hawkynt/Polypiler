using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
/// The records of shapes in classic Visual Basic (#1604, step 4) against the oracle, LibreOffice Basic
/// in VBA mode (ADR 2600): the standard module and the class module of each shape, loaded together,
/// print what the IR interpreter computes, a record written through an alias read through the original.
/// A function is called by its Visual Basic name: <c>Alias</c>, a keyword of <c>Declare</c>, is <c>Alias_</c>.
/// </summary>
[TestFixture, Layer("visualbasic")]
public sealed class VisualBasicShapeOracleTests {

  [TestCaseSource(typeof(VisualBasicProfile), nameof(VisualBasicProfile.All))]
  [RequiresToolchain(VisualBasicRunner.Toolchain)]
  public async Task TheShapes_PrintWhatTheInterpreterComputes(VisualBasicProfile profile) {
    var files = VisualBasicEmitter.Emit(ShapeCases.Module(), profile);
    var modules = files.ToDictionary(file => Path.GetFileNameWithoutExtension(file.Path), file => file.Content);
    var calls = ShapeCases.Calls();
    var cases = calls.Select(call => new VisualBasicCase($"{VisualBasicNaming.Valid(call.Function, "Function")}({(call.Argument is bool flag ? (flag ? "True" : "False") : System.Convert.ToString(call.Argument, CultureInfo.InvariantCulture))})")).ToList();
    var execution = await new VisualBasicRunner(new CrossLanguageRunner(Host, Toolchains)).ExecuteAsync(modules, cases);
    var sources = string.Join("\n", files.Select(file => file.Content));
    Assert.That(execution.Diagnostics, Is.Empty, string.Join("\n", execution.Diagnostics.Select(diagnostic => $"{diagnostic}: {diagnostic.Cause}")) + "\n" + sources);
    var expected = calls.Select(call => System.Convert.ToString(IrInterpreter.Call(ShapeCases.Source(), call.Function, [call.Argument]), CultureInfo.InvariantCulture)).ToList();
    Assert.That(execution.Outcomes!.Select(outcome => outcome.ToString()), Is.EqualTo(expected), sources);
  }

}
