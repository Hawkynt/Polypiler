using System;
using System.Collections.Generic;
using Polypiler.Core.DataFlow;
using Polypiler.Core.IR;

namespace Polypiler.Core.Optimize.DataFlow;

/// <summary>
/// A pass over DIR in the <see cref="PassStage.DataFlow"/> stage (#2212): it is registered like any other pass,
/// so that <c>--disable-opt</c>, the budget, the verification of what it changed and the remarks work for it.
/// </summary>
public interface IDirPass {

  /// <summary>The optimization number, <c>O</c> and four digits.</summary>
  string Id { get; }

  /// <summary>What it does, as <c>--explain-opt</c> names it.</summary>
  string Name { get; }

  /// <summary>Whether the pass may change a function: only a function some pass wants is converted to DIR.</summary>
  /// <param name="function">The function, as the rules left it.</param>
  /// <returns><see langword="true"/> to have it converted.</returns>
  bool Wants(IrFunction function);

  /// <summary>Runs the pass over a function.</summary>
  /// <param name="function">The function in DIR, which the pass changes in place.</param>
  /// <param name="context">Where the pass reports its work and what it changed.</param>
  /// <returns><see langword="true"/> when the pass changed the function.</returns>
  bool Run(DirFunction function, DirPassContext context);

}

/// <summary>What a <see cref="IDirPass"/> run reports: the work it did and the changes it made.</summary>
public sealed class DirPassContext {

  private readonly List<string> _applied = [];

  /// <summary>The context of a run over one function.</summary>
  /// <param name="module">The module of the function.</param>
  /// <param name="function">The name of the function.</param>
  public DirPassContext(IrModule module, string function) {
    ArgumentNullException.ThrowIfNull(module);
    ArgumentException.ThrowIfNullOrEmpty(function);
    this.Module = module;
    this.Function = function;
  }

  /// <summary>The module of the function, as the rules left it.</summary>
  public IrModule Module { get; }

  /// <summary>The name of the function.</summary>
  public string Function { get; }

  /// <summary>The work units the pass reported so far.</summary>
  public long Units { get; private set; }

  /// <summary>The changes the pass reported, each with what it changed.</summary>
  public IReadOnlyList<string> Applied => this._applied;

  /// <summary>Reports work: a unit for every value, block or edge the pass looked at.</summary>
  /// <param name="units">The units, not negative.</param>
  public void Spend(long units) {
    ArgumentOutOfRangeException.ThrowIfNegative(units);
    this.Units += units;
  }

  /// <summary>Reports a change, which becomes a remark of the pass.</summary>
  /// <param name="detail">What changed, for example <c>parameter s of block loop</c>.</param>
  public void Apply(string detail) {
    ArgumentException.ThrowIfNullOrEmpty(detail);
    this._applied.Add(detail);
  }

}
