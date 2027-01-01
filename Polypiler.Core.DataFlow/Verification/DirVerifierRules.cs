using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.DataFlow.Verification;

/// <summary>A rule of an operation family that <see cref="DirVerifier"/> runs on instructions, beside its structural rules.</summary>
public interface IDirVerifierRule {

  /// <summary>The name of the rule, unique in a registry.</summary>
  string Id { get; }

  /// <summary>Checks one instruction, reporting what it violates through the context.</summary>
  /// <param name="context">The instruction and where it stands.</param>
  void Check(DirRuleContext context);

}

/// <summary>An instruction as a rule sees it, and the way the rule reports.</summary>
public sealed class DirRuleContext {

  private readonly List<Diagnostic> _diagnostics;

  internal DirRuleContext(DirFunction function, DirBlock block, int index, DirInstruction instruction, DirModuleContext module, List<Diagnostic> diagnostics) {
    this.Function = function;
    this.Block = block;
    this.Index = index;
    this.Instruction = instruction;
    this.Module = module;
    this._diagnostics = diagnostics;
  }

  /// <summary>The function checked.</summary>
  public DirFunction Function { get; }

  /// <summary>The block that holds the instruction.</summary>
  public DirBlock Block { get; }

  /// <summary>The index of the instruction in its block.</summary>
  public int Index { get; }

  /// <summary>The instruction, with its arguments resolved.</summary>
  public DirInstruction Instruction { get; }

  /// <summary>The signatures and rules the verifier runs with.</summary>
  public DirModuleContext Module { get; }

  /// <summary>Reports a diagnostic.</summary>
  /// <param name="diagnostic">The diagnostic.</param>
  public void Report(Diagnostic diagnostic) {
    ArgumentNullException.ThrowIfNull(diagnostic);
    this._diagnostics.Add(diagnostic);
  }

  /// <summary>Reports <c>PLY4100</c> at the instruction.</summary>
  /// <param name="problem">What is wrong, for example <c>operand 1 of 'div.i32' has type i64, expected i32</c>.</param>
  public void ReportIllTyped(string problem) {
    ArgumentException.ThrowIfNullOrEmpty(problem);
    this._diagnostics.Add(DirVerifier.IllTyped(this.Function, this.Block, this.Index, this.Instruction.Result, problem));
  }

}

/// <summary>
/// The rules <see cref="DirVerifier"/> runs beyond its own: a rule registered here runs on every
/// instruction; a resolver names the rule of an operation, so that an operation family brings its rules
/// with it (the machine operations of #2222, the memory versions of #2213).
/// </summary>
public sealed class DirVerifierRuleRegistry {

  private readonly List<IDirVerifierRule> _rules = [];
  private readonly List<Func<DirOperation, IDirVerifierRule?>> _resolvers = [];

  /// <summary>The rules registered, in order.</summary>
  public IReadOnlyList<IDirVerifierRule> Rules => this._rules;

  /// <summary>Registers a rule that runs on every instruction.</summary>
  /// <param name="rule">The rule.</param>
  /// <returns>This registry.</returns>
  /// <exception cref="ArgumentException">A rule with the same <see cref="IDirVerifierRule.Id"/> is registered already.</exception>
  public DirVerifierRuleRegistry Register(IDirVerifierRule rule) {
    ArgumentNullException.ThrowIfNull(rule);
    if (this._rules.Any(registered => registered.Id == rule.Id))
      throw new ArgumentException($"A rule '{rule.Id}' is registered already.", nameof(rule));
    this._rules.Add(rule);
    return this;
  }

  /// <summary>Adds a resolver, which names the rule of an operation or <see langword="null"/> for none.</summary>
  /// <param name="resolver">The resolver.</param>
  /// <returns>This registry.</returns>
  public DirVerifierRuleRegistry AddResolver(Func<DirOperation, IDirVerifierRule?> resolver) {
    ArgumentNullException.ThrowIfNull(resolver);
    this._resolvers.Add(resolver);
    return this;
  }

  /// <summary>The rules that check an operation: every rule registered, then those the resolvers name, each once.</summary>
  /// <param name="operation">The operation.</param>
  /// <returns>The rules, in that order.</returns>
  public IEnumerable<IDirVerifierRule> RulesFor(DirOperation operation)
    => this._rules.Concat(this._resolvers.Select(resolver => resolver(operation)).OfType<IDirVerifierRule>()).Distinct(ReferenceEqualityComparer.Instance).Cast<IDirVerifierRule>();

}
