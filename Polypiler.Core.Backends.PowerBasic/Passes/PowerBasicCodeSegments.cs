using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.PowerBasic.Printing;
using Polypiler.Core.Backends.PowerBasic.Syntax;

namespace Polypiler.Core.Backends.PowerBasic.Passes;

/// <summary>
/// Splits a module too large for one 64 KiB code segment into far code segments with <c>$SEGMENT</c>
/// (#3707), as PowerBASIC 3.5 builds them: every <c>$SEGMENT</c> starts a code segment of its own for
/// the procedures after it. The size of a procedure is estimated by its printed text, so the same module
/// is always split the same way. A module whose procedures fit <see cref="SingleSegmentBudget"/> is left
/// as it is. Otherwise every declaration that is no procedure, and every procedure with an
/// <c>ON ERROR</c>, which PB-Compiler keeps in the main segment, stays in front in its order; the other
/// procedures follow in their order, packed into far segments of at most <see cref="FarSegmentBudget"/>.
/// </summary>
public static class PowerBasicCodeSegments {

  /// <summary>
  /// The most characters of procedure text a module keeps in its one segment. The main segment also
  /// holds the run time and the data: a Cipher translation of 35 754 characters (sum-checksum) did not
  /// fit, and its 11 244 characters of helpers took 18.6 KiB of code built with the optimizer.
  /// </summary>
  public const int SingleSegmentBudget = 24_000;

  /// <summary>The most characters of procedure text in one far segment, about two thirds of its 64 KiB at the ratio above, with room for a build without the optimizer.</summary>
  public const int FarSegmentBudget = 20_000;

  /// <summary>Splits a module with the default budgets.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module with its <c>$SEGMENT</c> lines; the module itself when it fits one segment.</returns>
  /// <exception cref="ArgumentException">A procedure that can move is larger than a far segment by itself.</exception>
  public static PbModule Place(PbModule module) => Place(module, SingleSegmentBudget, FarSegmentBudget);

  /// <summary>Splits a module.</summary>
  /// <param name="module">The module.</param>
  /// <param name="single">The most characters of procedure text the module keeps in one segment.</param>
  /// <param name="far">The most characters of procedure text in one far segment.</param>
  /// <returns>The module with its <c>$SEGMENT</c> lines; the module itself when it fits one segment.</returns>
  /// <exception cref="ArgumentException">A procedure that can move is larger than a far segment by itself.</exception>
  public static PbModule Place(PbModule module, int single, int far) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentOutOfRangeException.ThrowIfNegative(single);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(far);
    var procedures = module.Declarations.OfType<PbProcedure>().ToList();
    if (procedures.Sum(Cost) <= single)
      return module;

    var main = module.Declarations.Where(declaration => declaration is not PbProcedure procedure || HandlesErrors(procedure)).ToList();
    var moving = procedures.Where(procedure => !HandlesErrors(procedure)).ToList();
    if (moving.FirstOrDefault(procedure => Cost(procedure) > far) is { } large)
      throw new ArgumentException($"The module '{module.Name}' cannot be emitted: the procedure '{large.Name}' needs more than one code segment ({Cost(large)} characters, at most {far}).", nameof(module));

    var declarations = new List<PbDeclaration>(main);
    var used = far;
    foreach (var procedure in moving) {
      var cost = Cost(procedure);
      if (used + cost > far) {
        declarations.Add(new PbSegment { Leading = PbTrivia.Blank });
        used = 0;
      }

      declarations.Add(procedure);
      used += cost;
    }

    return module with { Declarations = declarations };
  }

  /// <summary>The estimated size of a procedure: the characters of its printed text.</summary>
  /// <param name="procedure">The procedure.</param>
  public static int Cost(PbProcedure procedure) => PbPrinter.Print(procedure).Length;

  /// <summary>Whether a procedure sets an error handler, anywhere in its body.</summary>
  /// <param name="procedure">The procedure.</param>
  public static bool HandlesErrors(PbProcedure procedure) {
    ArgumentNullException.ThrowIfNull(procedure);
    return procedure.Body.Any(HandlesErrors);
  }

  private static bool HandlesErrors(PbStatement statement) => statement switch {
    PbOnError => true,
    PbIf conditional => conditional.Branches.Any(branch => branch.Body.Any(HandlesErrors)) || (conditional.Else ?? []).Any(HandlesErrors),
    PbSelect select => select.Cases.Any(section => section.Body.Any(HandlesErrors)) || (select.Else ?? []).Any(HandlesErrors),
    PbDoLoop loop => loop.Body.Any(HandlesErrors),
    _ => false
  };

}
