using System.Collections.Generic;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Cost;
using Polypiler.Core.Recognize;

namespace Polypiler.Core.Optimize;

/// <summary>How much the optimizer does.</summary>
public enum OptimizationLevel {

  /// <summary>Nothing: the module stays as the frontend made it.</summary>
  None,

  /// <summary>Every rule of the table that is not switched off.</summary>
  Default

}

/// <summary>What the optimizer runs and how far.</summary>
public sealed record OptimizerOptions {

  /// <summary>The number of passes when nothing else is said.</summary>
  public const int DefaultPassLimit = 8;

  /// <summary>Whether the verifier checks the module after every rule application unless said otherwise: in a Debug build.</summary>
#if DEBUG
  public const bool DefaultVerify = true;
#else
  public const bool DefaultVerify = false;
#endif

  /// <summary>How much the optimizer does.</summary>
  public OptimizationLevel Level { get; init; } = OptimizationLevel.Default;

  /// <summary>The numbers of the rules that do not run.</summary>
  public IReadOnlySet<string> Disabled { get; init; } = new HashSet<string>();

  /// <summary>The most passes over the module; the rules run until a pass changes nothing or this many have run.</summary>
  public int PassLimit { get; init; } = DefaultPassLimit;

  /// <summary>The work each stage may spend on one function (#157); a function over it is left as it is for the rest of the stage.</summary>
  public OptimizationBudget Budget { get; init; } = OptimizationBudget.Default;

  /// <summary>Whether the IR verifier checks the module after every rule application, failing loudly on a rule that breaks it.</summary>
  public bool Verify { get; init; } = DefaultVerify;

  /// <summary>
  /// Whether the rules stage hands back the alternatives it recorded (ADR 0400): every rule application keeps
  /// the code it replaced as the original part of an <see cref="IrAlternative"/> or <see cref="IrAlternativeStmt"/>.
  /// Off, the default, every alternative is replaced by its chosen part before <see cref="Optimizer.Run"/>
  /// returns, so a caller that writes the module without legalizing it meets none.
  /// </summary>
  public bool KeepAlternatives { get; init; }

  /// <summary>Whether, after a pass over the legalized module, every analysis result it declared preserved is computed again and compared (#157, <c>PLY0354</c>).</summary>
  public bool VerifyPreserved { get; init; } = DefaultVerify;

  /// <summary>What the target says about the costs some rules ask for.</summary>
  public RuleTarget Target { get; init; } = RuleTarget.Neutral;

  /// <summary>Which observable behaviour the translation keeps (ADR 0014): a rule that changes a dimension it keeps does not apply.</summary>
  public CompatibilityContract Contract { get; init; } = CompatibilityContract.Default;

  /// <summary>Facts about the values of variables, by function, that a frontend, a recovery or the user supplied (#1998).</summary>
  public IReadOnlyDictionary<string, IReadOnlyList<IrValueFact>> Facts { get; init; } = new Dictionary<string, IReadOnlyList<IrValueFact>>();

  /// <summary>The sources of assumed facts the run authorises, such as an option; only proven facts and assumed facts from these drive a rewrite.</summary>
  public IReadOnlySet<string> Authorised { get; init; } = new HashSet<string>();

  /// <summary>The host's equivalence prover for proof-dependent recognition rules; absent refuses those rules.</summary>
  public IRecognitionProver? Prover { get; init; }

  /// <summary>
  /// The validator that checks every rewrite of a rule or a pass against the function before it (#2240): on in the
  /// test tiers, absent in a release, where it would cost a solver call per change. It never changes the output.
  /// </summary>
  public IRewriteValidator? ValidateRewrites { get; init; }

  /// <summary>The rules.</summary>
  public RuleTable Rules { get; init; } = RuleTable.Default;

  /// <summary>The passes of the DataFlow stage (#2212), in the order they run; <c>O0603</c> by default.</summary>
  public IReadOnlyList<DataFlow.IDirPass> DirPasses { get; init; } = DataFlow.DataFlowStage.DefaultPasses;

  /// <summary>
  /// The cost model of the target profile: with one, equality saturation (O0602) extracts the cheapest
  /// form of every pure expression region after the rule fixpoint; without one it does not run, as no
  /// form is cheaper than another.
  /// </summary>
  public ICostModel? Costs { get; init; }

  /// <summary>What extraction by <see cref="Costs"/> minimizes.</summary>
  public Objective Objective { get; init; } = Objective.Balanced;

  /// <summary>Functions entered outside ordinary exports, such as the source frontend's test functions.</summary>
  public IReadOnlySet<string> Roots { get; init; } = new HashSet<string>();

  /// <summary>Globals retained by a host or target profile, such as external or device storage, by name.</summary>
  public IReadOnlySet<string> GlobalRoots { get; init; } = new HashSet<string>();

}
