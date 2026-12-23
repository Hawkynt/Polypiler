using System;

namespace Polypiler.Core.Verification.Proofs;

/// <summary>What a prover may spend on one obligation.</summary>
/// <param name="MaxInputBits">
/// The most input bits an exhaustive proof enumerates: the sum of the widths of the inputs. Beyond it
/// nothing is evaluated.
/// </param>
/// <param name="SolverTimeout">
/// The time a solver may take for one obligation, over all its widths; <see langword="null"/> stands
/// for <see cref="DefaultSolverTimeout"/>, and zero lets the solver take none. Only a solver reads it.
/// It is a safety net behind <paramref name="SolverWork"/>: which verdict a proof gets must not depend
/// on how fast the machine is, so the work decides, and the time only stops a solver that hangs.
/// </param>
/// <param name="SolverWork">
/// The work a solver may spend on one obligation, over all its widths, in the solver's resource units
/// (Z3's <c>rlimit</c>); <see langword="null"/> stands for <see cref="DefaultSolverWork"/>. Work is
/// counted the same on every machine and under every load, so running out of it gives the same
/// verdict everywhere.
/// </param>
public sealed record ProofBudget(int MaxInputBits = 24, TimeSpan? SolverTimeout = null, long? SolverWork = null) {

  /// <summary>
  /// The time a solver gets when the budget names none: ten minutes. <see cref="DefaultSolverWork"/>
  /// takes seconds on an idle machine, but a machine under load was measured to run the solver some
  /// thirty times slower, so the time only stops a solver that hangs.
  /// </summary>
  public static readonly TimeSpan DefaultSolverTimeout = TimeSpan.FromMinutes(10);

  /// <summary>
  /// The work a solver gets when the budget names none: twenty million of Z3's resource units, some
  /// seven times the most any recognition proof of the fixtures and the tests spends (2,840,228, the
  /// 64-bit parity of O0103) and about the five seconds the time limit used to give, on an idle machine.
  /// </summary>
  public const long DefaultSolverWork = 20_000_000;

  /// <summary>The budget every prover uses unless told otherwise.</summary>
  public static ProofBudget Default { get; } = new();

  /// <summary>The solver's time for one obligation, with <see langword="null"/> read as <see cref="DefaultSolverTimeout"/>.</summary>
  public TimeSpan EffectiveSolverTimeout => this.SolverTimeout ?? DefaultSolverTimeout;

  /// <summary>The solver's work for one obligation, with <see langword="null"/> read as <see cref="DefaultSolverWork"/>.</summary>
  public long EffectiveSolverWork => this.SolverWork ?? DefaultSolverWork;

}
