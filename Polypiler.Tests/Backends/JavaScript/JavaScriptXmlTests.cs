using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.JavaScript;

/// <summary>
/// JavaScript has no form of the XML of the IR (#2746): every operation of <see cref="IrXml"/> is refused
/// by its name in every profile, never written as another operation.
/// </summary>
[TestFixture]
public sealed class JavaScriptXmlTests {

  private static IEnumerable<IrIntrinsicOp> Operations => IrXml.Operations;

  [TestCaseSource(nameof(Operations))]
  public void AnOperationOnXml_IsRefusedByName(IrIntrinsicOp op) {
    var parameters = IrXml.OperandsOf(op).Select((type, index) => new IrLocal("p" + index, type)).ToList();
    var result = IrXml.ResultOf(op);
    var function = new IrFunction("f", true, result, parameters, [], new IrBlock([new IrReturn(IrXml.Of(op, [.. parameters.Select(parameter => new IrLocalRef(parameter))]))]));
    var module = new IrModule("M", [function]);
    foreach (var profile in JavaScriptProfile.LevelNames.Select(level => JavaScriptProfile.Parse(level)))
      Assert.That(JavaScriptEmitter.Check(module, profile).Select(problem => problem.Message),
        Is.EqualTo(new[] { $"'{op}' cannot be expressed in JavaScript profile '{profile.LevelName}'" }), profile.LevelName);
  }

}
