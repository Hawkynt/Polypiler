using System.Collections.Generic;

namespace Polypiler.Tooling.Cipher;

public sealed partial class KatHarness {

  /// <summary>A translation to VBScript has no test project yet: it is translated and not run.</summary>
  private KatTargetResult RunVBScript(string folder, KatTarget target, IReadOnlyList<(KatAlgorithm Algorithm, KatVector Vector)> checkable)
    => new(target.Name, KatStage.Translated, $"no test project for {target.Name} yet", 0, []);

}
