using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Lowering;

/// <summary>
/// The state of a script (#1903): a <c>my</c> variable of the file's top level that a sub uses keeps its
/// value from one call to the next, as perl keeps the variable of the file's pad (perlsub, "Private
/// Variables via my()" and "Persistent variables with closures"). It becomes a global of the module.
/// Each function reads it through a local that stands in for it, as any other lexical is read, and a
/// pass replaces that local with the global once the functions are lowered.
/// </summary>
internal sealed partial class PerlLowerer {

  /// <summary>The top-level lexicals that subs use: the local that stands in for each, and its global.</summary>
  private readonly Dictionary<PerlLexical, (IrLocal Local, IrGlobal Global)> _state = new(ReferenceEqualityComparer.Instance);

  /// <summary>
  /// Makes a global of each <c>my</c> scalar, array or hash of the top level that a sub of the module or an
  /// anonymous sub uses, of the type its declaration gives it. One a method uses, or one whose declaration
  /// gives it a type other than a scalar's, a list or a map (an array, which the IR's globals never
  /// replace, or a reference), stays a local of <c>main</c>, which the sub then reads from an enclosing
  /// scope, refused as before.
  /// </summary>
  /// <param name="program">The top-level statements of the script.</param>
  private void CollectModuleState(List<PerlStatement> program) {
    var functions = new HashSet<PerlSub>(this._subs.Values.Select(entry => entry.Sub), ReferenceEqualityComparer.Instance);
    var anonymous = program.SelectMany(statement => PerlWalk.Descendants(statement)).OfType<PerlAnonSub>().Select(anon => anon.Sub);
    var used = new HashSet<PerlLexical>(Lexicals(functions.Concat(anonymous)), ReferenceEqualityComparer.Instance);
    used.ExceptWith(Lexicals(this._document.Subs.Select(declaration => declaration.Sub).Where(sub => !functions.Contains(sub))));
    var taken = this._subs.Values.Select(entry => entry.Name).Append(this.ProgramName()).Concat(this._globals.Select(global => global.Name)).ToHashSet();

    foreach (var (lexical, type) in this.DeclaredTypes(program, used)) {
      var name = lexical.Name;
      for (var suffix = 2; !taken.Add(name); ++suffix)
        name = $"{lexical.Name}_{suffix}";
      var global = new IrGlobal(name, type, Empty(type));
      this._globals.Add(global);
      this._state[lexical] = (new IrLocal(name, type), global);
    }
  }

  private static PerlDeclaration? Declaration(PerlStatement statement) => statement switch {
    PerlExpressionStatement { Modifier: null, Expression: PerlDeclaration { Kind: PerlDeclarator.My } declaration } => declaration,
    PerlExpressionStatement { Modifier: null, Expression: PerlAssign { Operator: "=", Target: PerlDeclaration { Kind: PerlDeclarator.My } declaration } } => declaration,
    _ => null
  };

  /// <summary>The lexicals the subs use, those of the anonymous subs within them included.</summary>
  private static IEnumerable<PerlLexical> Lexicals(IEnumerable<PerlSub> subs)
    => subs.SelectMany(sub => PerlWalk.Descendants(sub)).OfType<PerlVariable>().Select(variable => variable.Lexical).OfType<PerlLexical>();

  /// <summary>
  /// The lexicals of <paramref name="used"/> that a top-level <c>my</c> declares, in order, with the type its
  /// declaration gives each in <c>main</c>: a scalar of any kind, a list or a map. They are found by lowering
  /// <c>main</c> up to its first refusal and leaving no trace of it; a lexical of another type, or one declared
  /// after the refusal, is not among them.
  /// </summary>
  private List<(PerlLexical Lexical, IrType Type)> DeclaredTypes(List<PerlStatement> program, HashSet<PerlLexical> used) {
    var declared = new List<(PerlLexical, IrType)>();
    this.Speculatively(() => {
      this.ResetSubState("main", this.ProgramName(), null, IrType.Void);
      foreach (var statement in program) {
        this.LowerStatement(statement, [], PerlWant.Void, false);
        var lexicals = Declaration(statement)?.Variables.Select(variable => variable.Lexical).OfType<PerlLexical>() ?? [];
        foreach (var lexical in lexicals.Where(used.Contains).Where(this._variables.ContainsKey)) {
          var type = this._variables[lexical].Type;
          if (type is { IsVariant: true } or { IsList: true } or { Kind: IrTypeKind.Map })
            declared.Add((lexical, type));
        }
      }
    });
    return declared;
  }

  /// <summary>The value a variable of the state holds before its declaration runs: undef, or an empty list or map.</summary>
  private static IrExpr Empty(IrType type) => type.IsVariant
    ? Undefined()
    : new IrCollection(type.IsList ? IrCollectionOp.ListNew : IrCollectionOp.MapNew, type, []);

  /// <summary>Every function reads the variables of the state through their stand-ins.</summary>
  private void SeedModuleState() {
    foreach (var (lexical, slot) in this._state)
      this._variables[lexical] = slot.Local;
  }

  /// <summary>The function with every stand-in of the state replaced by its global.</summary>
  private IrFunction WithModuleState(IrFunction function)
    => this._state.Count == 0 ? function : function with { Body = this.StateBlock(function.Body) };

  private IrGlobal? StateGlobal(IrLocal local)
    => this._state.Values.FirstOrDefault(slot => ReferenceEquals(slot.Local, local)).Global;

  private IrBlock StateBlock(IrBlock block) => new([.. block.Statements.Select(this.StateStatement)]);

  private IrStmt StateStatement(IrStmt statement) {
    if (statement is IrBlock block)
      return this.StateBlock(block);
    if (statement is IrAssign assign && this.StateGlobal(assign.Local) is { } global)
      return new IrGlobalAssign(global, this.StateExpression(assign.Value));
    return IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.StateExpression)], [.. IrTree.Blocks(statement).Select(this.StateBlock)]);
  }

  private IrExpr StateExpression(IrExpr expression) {
    switch (expression) {
      case IrLocalRef reference when this.StateGlobal(reference.Local) is { } global:
        return new IrGlobalRef(global);
      case IrLambda lambda:
        return lambda with { Captures = [.. lambda.Captures.Where(local => this.StateGlobal(local) is null)], Body = this.StateBlock(lambda.Body) };
    }
    var operands = IrTree.Operands(expression);
    return operands.Count == 0 ? expression : IrTree.With(expression, [.. operands.Select(this.StateExpression)]);
  }

}
