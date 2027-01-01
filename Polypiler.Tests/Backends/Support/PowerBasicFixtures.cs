using System.Collections.Generic;
using System.Linq;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Core.Optimize.Target;
using Polypiler.Core.Recognize;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>A module as the PowerBASIC backend writes it: the file, the emitted module and the PowerBASIC name of each function, or the problems that refuse it.</summary>
internal sealed record PowerBasicTranslation(IReadOnlyList<GeneratedFile>? Files, IrModule? Module, IReadOnlyDictionary<string, string>? Names, IReadOnlyList<string> Problems);

/// <summary>Translates a module the way <c>polypiler translate --to powerbasic</c> does.</summary>
internal static class PowerBasicFixtures {

  /// <summary>Imports C# methods of a snippet class and translates them.</summary>
  public static PowerBasicTranslation Snippet(string methods, PowerBasicProfile? profile = null)
    => Translate(PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(methods)), profile);

  /// <summary>Optimizes, legalizes and emits a module for a profile, the default one unless another is given, with every target pass unless the options say otherwise.</summary>
  public static PowerBasicTranslation Translate(IrModule imported, PowerBasicProfile? profile = null, TargetPassOptions? passes = null) {
    profile ??= PowerBasicProfile.Default;
    var optimized = Optimizer.Run(imported, new OptimizerOptions { Target = RuleTarget.Neutral }).Module;
    var legalized = PowerBasicEmitter.Legalize(optimized, () => PrecomputedImplementations.Module, profile);
    var module = IrPassPipeline.Default.Run(legalized, new OptimizerOptions()).Module;
    var problems = PowerBasicEmitter.Check(module, profile);
    if (problems.Count > 0)
      return new(null, null, null, [.. problems.Select(problem => problem.ToString())]);

    var files = PowerBasicEmitter.Emit(module, profile, passes ?? TargetPassOptions.Default).Files;
    return new(files, module, PowerBasicEmitter.FunctionNames(module, profile), []);
  }

}
