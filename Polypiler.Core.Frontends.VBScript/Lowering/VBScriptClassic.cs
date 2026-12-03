using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.VBScript.Parsing;
using Polypiler.Core.IR;
using Polypiler.Core.Frontends.VisualBasic.Parsing;

namespace Polypiler.Core.Frontends.VBScript.Lowering;

/// <summary>
/// A VBScript program as the classic Visual Basic module it is (#1592, ADR 0300): VBScript's values
/// are VBA's <c>Variant</c>s, so a program of procedures, constants and variables of the module is
/// written as the classic syntax and lowered by the shared component
/// (<c>Polypiler.Core.Languages.VisualBasic</c>) - every value a <c>Variant</c> its framework types or
/// leaves dynamic, every operation VBA's. A contract types a parameter or a result as an
/// <c>As</c> clause would. A program with what the classic lowering has no form of - a class, an
/// object, <c>Set</c>, <c>For Each</c> over anything but an array a name holds, <c>On Error</c> inside a block, code outside a procedure, an unsupported
/// construct, or no procedure at all - is no classic module (<see langword="null"/>) and keeps
/// VBScript's own lowering.
/// </summary>
internal static class VBScriptClassic {

  /// <summary>The classic names of the scalar types a contract can state.</summary>
  private static readonly Dictionary<IrType, string> _typeNames = new() {
    [IrType.Bool] = "Boolean",
    [IrType.U8] = "Byte",
    [IrType.I16] = "Integer",
    [IrType.I32] = "Long",
    [IrType.I64] = "LongLong",
    [IrType.F32] = "Single",
    [IrType.F64] = "Double",
    [IrType.String] = "String"
  };

  /// <summary>Thrown inside the conversion where a construct has no classic form.</summary>
  private sealed class NoClassicForm : Exception;

  /// <summary>The program as a classic module, or <see langword="null"/> where it has a construct the classic lowering does not take.</summary>
  /// <param name="program">The parsed program.</param>
  /// <param name="contracts">The contracts of its procedures.</param>
  /// <returns>The module.</returns>
  public static VbaModule? Module(VbsProgram program, VBScriptContracts contracts) {
    // A program without a procedure is a table of constants, which VBScript's lowering keeps as the module's constants.
    if (!program.TopLevelStatements.Any(statement => statement is VbsProcedureDecl))
      return null;

    try {
      var declarations = new List<VbaDeclaration>();
      if (program.OptionExplicit)
        declarations.Add(new VbaOption("Explicit", 1));
      foreach (var statement in program.TopLevelStatements)
        declarations.Add(statement switch {
          VbsConstDecl constant => new VbaConstDeclaration(constant.IsPublic, constant.Name, null, Constant(constant.Value), constant.Line),
          VbsDimDecl dim => new VbaVariableDeclaration(dim.IsPublic, [.. dim.Variables.Select(Variable)], dim.Line),
          VbsProcedureDecl { Kind: VbsProcedureKind.Function or VbsProcedureKind.Sub } procedure => Procedure(procedure, contracts),
          _ => throw new NoClassicForm()
        });

      return new VbaModule(null, declarations);
    } catch (NoClassicForm) {
      return null;
    }
  }

  private static VbaTypeRef? Contract(VBScriptContracts contracts, string key, int line)
    => !contracts.TryGet(key, out var type) ? null : _typeNames.TryGetValue(type, out var name) ? new VbaTypeRef(name, line) : throw new NoClassicForm();

  private static VbaProcedure Procedure(VbsProcedureDecl procedure, VBScriptContracts contracts) {
    var parameters = procedure.Parameters.Select(parameter => new VbaParameter(!parameter.ByRef, false, parameter.Name,
      Contract(contracts, $"{procedure.Name}.{parameter.Name}", parameter.Line), false, null, parameter.Line)).ToList();
    var isFunction = procedure.Kind == VbsProcedureKind.Function;
    var returns = isFunction ? Contract(contracts, $"{procedure.Name}.return", procedure.Line) : null;
    return new VbaProcedure(procedure.IsPublic, isFunction, procedure.Name, parameters, returns, false, Statements(procedure.Body), procedure.Line);
  }

  private static VbaVariable Variable(VbsDimVar variable)
    => new(variable.Name, null, variable.IsArray && variable.UpperBound is null, variable.UpperBound is { } upper ? [new VbaBound(null, Expression(upper))] : [], variable.Line);

  private static List<VbaStatement> Statements(IReadOnlyList<VbsStmt> statements) => [.. statements.SelectMany(Lowered)];

  /// <summary>A statement as the classic statements it is: one, or for <c>For Each</c> over an array the counted loop it stands for.</summary>
  private static IEnumerable<VbaStatement> Lowered(VbsStmt statement) => statement is VbsForEachStmt loop ? ForEach(loop) : [Statement(statement)];

  /// <summary>
  /// <c>For Each item In array</c> as the loop it is over an array a name holds: a counter from
  /// <c>LBound</c> to <c>UBound</c>, the item the element at it. The body must not assign the array,
  /// whose elements VBScript reads from the array as it was when the loop began.
  /// </summary>
  private static IEnumerable<VbaStatement> ForEach(VbsForEachStmt loop) {
    if (loop.Collection is not VbsIdentExpr { Name: var array } || Assigns(loop.Body, array))
      throw new NoClassicForm();

    var counter = $"plyEach{loop.Line}_{loop.Column}";
    VbaExpr Array() => new VbaName(array, "", loop.Line);
    VbaExpr Bound(string function) => new VbaCall(new VbaName(function, "", loop.Line), [Array()], loop.Line);
    var item = new VbaAssign(new VbaName(loop.Variable, "", loop.Line), new VbaCall(Array(), [new VbaName(counter, "", loop.Line)], loop.Line), loop.Line);
    return [
      new VbaDim([new VbaVariable(counter, null, false, [], loop.Line)], loop.Line),
      new VbaFor(counter, Bound("LBound"), Bound("UBound"), null, [item, .. Statements(loop.Body)], loop.Line)
    ];
  }

  /// <summary>Whether statements assign a name, resize it or count a loop with it, also in their blocks.</summary>
  private static bool Assigns(IReadOnlyList<VbsStmt> statements, string name) {
    bool Named(VbsExpr target) => target switch {
      VbsIdentExpr identifier => string.Equals(identifier.Name, name, StringComparison.OrdinalIgnoreCase),
      VbsCallOrIndexExpr element => Named(element.Target),
      _ => false
    };

    return statements.Any(statement => statement switch {
      VbsAssignStmt assign => Named(assign.Target),
      VbsReDimStmt redim => redim.Variables.Any(variable => string.Equals(variable.Name, name, StringComparison.OrdinalIgnoreCase)),
      VbsForStmt loop => string.Equals(loop.Variable, name, StringComparison.OrdinalIgnoreCase) || Assigns(loop.Body, name),
      VbsForEachStmt loop => string.Equals(loop.Variable, name, StringComparison.OrdinalIgnoreCase) || Assigns(loop.Body, name),
      VbsIfStmt conditional => Assigns(conditional.ThenBody, name) || conditional.ElseIfs.Any(branch => Assigns(branch.Body, name)) || conditional.ElseBody is { } otherwise && Assigns(otherwise, name),
      VbsSelectStmt choice => choice.Cases.Any(section => Assigns(section.Body, name)) || choice.ElseBody is { } otherwise && Assigns(otherwise, name),
      VbsDoLoopStmt loop => Assigns(loop.Body, name),
      // A procedure called may assign a module variable: only a local is safe.
      VbsCallStmt => true,
      _ => false
    });
  }

  private static VbaStatement Statement(VbsStmt statement) => statement switch {
    VbsConstDecl constant => new VbaLocalConst(constant.Name, null, Constant(constant.Value), constant.Line),
    VbsDimDecl dim => new VbaDim([.. dim.Variables.Select(Variable)], dim.Line),
    VbsReDimStmt redim when redim.Variables.All(variable => variable.UpperBound is not null)
      => new VbaReDim(redim.Preserve, [.. redim.Variables.Select(variable => new VbaReDimItem(new VbaName(variable.Name, "", variable.Line), [new VbaBound(null, Expression(variable.UpperBound!))], null))], redim.Line),
    VbsAssignStmt { IsSet: false } assign => new VbaAssign(Expression(assign.Target), Expression(assign.Value), assign.Line),
    VbsCallStmt call => new VbaCallStatement(Expression(call.Target), [.. call.Arguments.Select(Expression)], call.Line),
    VbsIfStmt conditional => new VbaIf([new VbaIfBranch(Expression(conditional.Condition), Statements(conditional.ThenBody)),
      .. conditional.ElseIfs.Select(branch => new VbaIfBranch(Expression(branch.Condition), Statements(branch.Body)))],
      conditional.ElseBody is null ? null : Statements(conditional.ElseBody), conditional.Line),
    VbsSelectStmt choice => new VbaSelect(Expression(choice.Expression),
      [.. choice.Cases.Select(section => new VbaCase([.. section.Expressions.Select(value => new VbaCaseClause(Expression(value), null, null))], Statements(section.Body)))],
      choice.ElseBody is null ? null : Statements(choice.ElseBody), choice.Line),
    VbsForStmt loop => new VbaFor(loop.Variable, Expression(loop.Start), Expression(loop.End), loop.Step is null ? null : Expression(loop.Step), Statements(loop.Body), loop.Line),
    VbsDoLoopStmt loop => new VbaDo(!loop.IsPostCondition, loop.IsUntil, loop.Condition is null ? null : Expression(loop.Condition), Statements(loop.Body), loop.Line),
    VbsExitStmt { Kind: not VbsExitKind.Property } exit => new VbaExit(exit.Kind.ToString(), exit.Line),
    VbsOnErrorStmt onError => new VbaOnError(onError.ResumeNext ? null : "0", onError.Line),
    _ => throw new NoClassicForm()
  };

  /// <summary>
  /// The value of a constant, which the parser takes only as a literal or a number with one sign before
  /// it, as cscript does (#1725); <c>Empty</c>, <c>Null</c> and <c>Nothing</c> have no classic form.
  /// </summary>
  private static VbaExpr Constant(VbsExpr value) => value switch {
    VbsIntLit or VbsFloatLit or VbsStringLit or VbsBoolLit or VbsUnaryExpr => Expression(value),
    _ => throw new NoClassicForm()
  };

  private static VbaExpr Expression(VbsExpr expression) => expression switch {
    VbsIntLit integer => new VbaInteger(integer.Value, "", integer.Value.ToString(System.Globalization.CultureInfo.InvariantCulture).TrimStart('-').Length, false, integer.Line),
    VbsFloatLit real => new VbaFloat(real.Value, "", real.Line),
    VbsStringLit text => new VbaString(text.Value, text.Line),
    VbsBoolLit truth => new VbaBoolean(truth.Value, truth.Line),
    VbsEmptyLit empty => new VbaEmpty(empty.Line),
    VbsNullLit none => new VbaNull(none.Line),
    VbsIdentExpr name => new VbaName(name.Name, "", name.Line),
    // A unary plus is its operand, as the classic parser reads it.
    VbsUnaryExpr { Op: VbsUnaryOp.Plus } plus => Expression(plus.Operand),
    VbsUnaryExpr unary => new VbaUnary(unary.Op == VbsUnaryOp.Negate ? "-" : "Not", Expression(unary.Operand), unary.Line),
    VbsBinaryExpr { Op: not VbsBinaryOp.Is } binary => new VbaBinary(Expression(binary.Left), Operator(binary.Op), Expression(binary.Right), binary.Line),
    VbsCallOrIndexExpr call => new VbaCall(Expression(call.Target), [.. call.Arguments.Select(Expression)], call.Line),
    // The members of Err, which the classic lowering knows; a member of an object has no classic form yet.
    VbsMemberExpr { Target: VbsIdentExpr { Name: var name } } member when string.Equals(name, "Err", StringComparison.OrdinalIgnoreCase)
      => new VbaMember(Expression(member.Target), member.Member, member.Line),
    _ => throw new NoClassicForm()
  };

  private static string Operator(VbsBinaryOp op) => op switch {
    VbsBinaryOp.Power => "^",
    VbsBinaryOp.Multiply => "*",
    VbsBinaryOp.Divide => "/",
    VbsBinaryOp.IntDivide => "\\",
    VbsBinaryOp.Mod => "Mod",
    VbsBinaryOp.Add => "+",
    VbsBinaryOp.Subtract => "-",
    VbsBinaryOp.Concat => "&",
    VbsBinaryOp.Equal => "=",
    VbsBinaryOp.NotEqual => "<>",
    VbsBinaryOp.Less => "<",
    VbsBinaryOp.LessEqual => "<=",
    VbsBinaryOp.Greater => ">",
    VbsBinaryOp.GreaterEqual => ">=",
    VbsBinaryOp.And => "And",
    VbsBinaryOp.Or => "Or",
    _ => "Xor"
  };

}
