using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.VBScript.Parsing;
using Polypiler.Core.Frontends.VisualBasic.Lowering;
using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VBScript.Lowering;

/// <summary>
/// A VBScript program as the classic Visual Basic module it is (#1592, ADR 0300): VBScript's values
/// are VBA's <c>Variant</c>s, so the program is written as the classic syntax and lowered by the shared
/// component (<c>Polypiler.Core.Languages.VisualBasic</c>) - every value a <c>Variant</c> its framework
/// types or leaves dynamic, every operation VBA's, a class of the program a class of the IR. A contract
/// types a parameter, a result or a variable as an <c>As</c> clause would. The statements outside every
/// procedure are the script's body, the <c>Sub</c> <c>Main</c> (<c>_TopLevel</c> where the program has a
/// <c>Main</c> itself). A construct without a classic form becomes an unsupported one, which the lowering
/// reports where it stands.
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

  /// <summary>Thrown inside the conversion where a construct has no classic form; the statement or the declaration it is in becomes an unsupported one.</summary>
  private sealed class Refused(string construct, int line) : Exception(construct) {

    public string Construct { get; } = construct;

    public int Line { get; } = line;

  }

  /// <summary>The program as a classic module.</summary>
  /// <param name="program">The parsed program.</param>
  /// <param name="contracts">The contracts of its procedures, variables and fields.</param>
  /// <returns>The module.</returns>
  public static VbaModule Module(VbsProgram program, VBScriptContracts contracts) {
    var declarations = new List<VbaDeclaration>();
    if (program.OptionExplicit)
      declarations.Add(new VbaOption("Explicit", 1));

    var body = program.TopLevelStatements.Where(statement => statement is not (VbsConstDecl or VbsDimDecl or VbsProcedureDecl or VbsClassDecl)).ToList();
    // Without Option Explicit a name a procedure assigns is a local of its own unless the script declares it.
    var outer = program.OptionExplicit ? null
      : new HashSet<string>(program.TopLevelStatements.SelectMany(Variables).Concat(body.SelectMany(Assigned).Select(name => name.Name)), StringComparer.OrdinalIgnoreCase);
    // A ReDim of a name no Dim declared declares a dynamic array, Option Explicit or not (#1891): one of
    // the script at the top of it, a local of a procedure in one.
    var script = new HashSet<string>(program.TopLevelStatements.SelectMany(Variables), StringComparer.OrdinalIgnoreCase);
    var resized = body.SelectMany(Resized).Where(name => script.Add(name.Name)).Select(name => new VbaVariable(name.Name, null, true, [], name.Line)).ToList();
    if (resized.Count > 0)
      declarations.Add(new VbaVariableDeclaration(true, resized, resized[0].Line));
    outer?.UnionWith(script);
    foreach (var statement in program.TopLevelStatements) {
      switch (statement) {
        case VbsConstDecl or VbsDimDecl or VbsProcedureDecl or VbsClassDecl:
          declarations.AddRange(Declared(() => Declarations(statement, contracts, outer, script)));
          break;
      }
    }

    if (body.Count > 0) {
      // A name the body assigns without declaring it is a variable of the script, as cscript makes it one.
      if (!program.OptionExplicit) {
        var declared = new HashSet<string>(script, StringComparer.OrdinalIgnoreCase);
        var undeclared = body.SelectMany(Assigned).Where(name => declared.Add(name.Name)).Select(name => new VbaVariable(name.Name, null, false, [], name.Line)).ToList();
        if (undeclared.Count > 0)
          declarations.Add(new VbaVariableDeclaration(true, undeclared, undeclared[0].Line));
      }

      var named = program.TopLevelStatements.OfType<VbsProcedureDecl>().Any(procedure => string.Equals(procedure.Name, "Main", StringComparison.OrdinalIgnoreCase));
      declarations.Add(new VbaProcedure(true, false, named ? "_TopLevel" : "Main", [], null, false, Statements(body), body[0].Line));
    }

    return new VbaModule(null, declarations);
  }

  /// <summary>
  /// The names a declaration of the script declares that a variable cannot take: a class's is not one, as
  /// cscript makes a variable the script assigns beside a class of its name (#1882).
  /// </summary>
  private static IEnumerable<string> Variables(VbsStmt statement) => statement is VbsClassDecl ? [] : Declared(statement);

  /// <summary>The names a declaration of the script declares.</summary>
  private static IEnumerable<string> Declared(VbsStmt statement) => statement switch {
    VbsConstDecl constants => constants.Constants.Select(constant => constant.Name),
    VbsDimDecl dim => dim.Variables.Select(variable => variable.Name),
    VbsProcedureDecl procedure => [procedure.Name],
    VbsClassDecl type => [type.Name],
    _ => []
  };

  /// <summary>The names a statement assigns or counts a loop with that may become a variable: a built-in constant never does (#1866).</summary>
  private static IEnumerable<(string Name, int Line)> Assigned(VbsStmt statement) => Targets(statement).Where(name => !VbaIntrinsicConstants.IsConstant(name.Name));

  /// <summary>The names a statement assigns or counts a loop with, in its blocks too, each with its line.</summary>
  private static IEnumerable<(string Name, int Line)> Targets(VbsStmt statement) {
    IEnumerable<(string, int)> own = statement switch {
      VbsAssignStmt { Target: VbsIdentExpr name } => [(name.Name, name.Line)],
      VbsForStmt loop => [(loop.Variable, loop.Line)],
      VbsForEachStmt loop => [(loop.Variable, loop.Line)],
      _ => []
    };
    return own.Concat(Inner(statement).SelectMany(Targets));
  }

  /// <summary>The names a statement resizes with <c>ReDim</c>, in its blocks too, each with its line.</summary>
  private static IEnumerable<(string Name, int Line)> Resized(VbsStmt statement)
    => (statement is VbsReDimStmt resize ? resize.Variables.Select(variable => (variable.Name, variable.Line)) : []).Concat(Inner(statement).SelectMany(Resized));

  /// <summary>The names a statement declares as a local, a <c>Dim</c> or a <c>Const</c> in its blocks too.</summary>
  private static IEnumerable<string> Locals(VbsStmt statement)
    => (statement is VbsConstDecl or VbsDimDecl ? Declared(statement) : []).Concat(Inner(statement).SelectMany(Locals));

  /// <summary>The statements of the blocks a statement holds.</summary>
  private static IEnumerable<VbsStmt> Inner(VbsStmt statement) => statement switch {
    VbsForStmt loop => loop.Body,
    VbsForEachStmt loop => loop.Body,
    VbsIfStmt conditional => conditional.ThenBody.Concat(conditional.ElseIfs.SelectMany(branch => branch.Body)).Concat(conditional.ElseBody ?? []),
    VbsSelectStmt choice => choice.Cases.SelectMany(section => section.Body).Concat(choice.ElseBody ?? []),
    VbsDoLoopStmt loop => loop.Body,
    VbsWithStmt block => block.Body,
    _ => []
  };

  /// <summary>The declarations a conversion gives, or the unsupported one it refuses.</summary>
  private static IEnumerable<VbaDeclaration> Declared(Func<IEnumerable<VbaDeclaration>> convert) {
    try {
      return [.. convert()];
    } catch (Refused refused) {
      return [new VbaUnsupportedDeclaration(refused.Construct, refused.Line)];
    }
  }

  private static IEnumerable<VbaDeclaration> Declarations(VbsStmt statement, VBScriptContracts contracts, HashSet<string>? outer, HashSet<string> script) {
    switch (statement) {
      case VbsConstDecl constants:
        return [.. constants.Constants.Select(constant => new VbaConstDeclaration(constants.IsPublic, constant.Name, null, Constant(constant.Value), constant.Line))];
      case VbsDimDecl dim:
        return [new VbaVariableDeclaration(true, [.. dim.Variables.Select(variable => Variable(variable, Contract(contracts, variable.Name, variable.Line)))], dim.Line)];
      case VbsProcedureDecl { Kind: VbsProcedureKind.Function or VbsProcedureKind.Sub } procedure:
        return [Procedure(procedure, procedure.Name, contracts, outer, script)];
      case VbsProcedureDecl procedure:
        throw new Refused("a Property outside a Class", procedure.Line);
      default:
        return Class((VbsClassDecl)statement, contracts, outer is null ? null : Members(outer, (VbsClassDecl)statement), Members(script, (VbsClassDecl)statement));
    }
  }

  /// <summary>A class: its variables its fields, its procedures and properties its members, the default one marked.</summary>
  private static IEnumerable<VbaDeclaration> Class(VbsClassDecl type, VBScriptContracts contracts, HashSet<string>? outer, HashSet<string> seen) {
    var fields = type.Fields.Select(dim => new VbaVariableDeclaration(dim.IsPublic,
      [.. dim.Variables.Select(variable => Variable(variable, Contract(contracts, $"{type.Name}.{variable.Name}", variable.Line)))], dim.Line)).ToList();
    var members = type.Members.Select(member => Procedure(member, $"{type.Name}.{member.Name}", contracts, outer, seen) with {
      Accessor = member.Kind switch {
        VbsProcedureKind.PropertyGet => VbaAccessor.Get,
        VbsProcedureKind.PropertyLet => VbaAccessor.Let,
        VbsProcedureKind.PropertySet => VbaAccessor.Set,
        _ => VbaAccessor.None
      },
      IsDefault = member.IsDefault
    }).ToList();
    return [new VbaClassDeclaration(type.Name, fields, members, type.Line)];
  }

  /// <summary>The names a member of a class sees: those of the script, the fields and the members of its class.</summary>
  private static HashSet<string> Members(HashSet<string> outer, VbsClassDecl type)
    => new(outer.Concat(type.Fields.SelectMany(Declared)).Concat(type.Members.Select(member => member.Name)), StringComparer.OrdinalIgnoreCase);

  /// <summary>The classic type a contract states for a key, or <see langword="null"/> where none does.</summary>
  private static VbaTypeRef? Contract(VBScriptContracts contracts, string key, int line) {
    if (!contracts.TryGet(key, out var type))
      return null;
    if (_typeNames.TryGetValue(type, out var name))
      return new VbaTypeRef(name, line);
    if (type is { Kind: IrTypeKind.Object, ClassType: { } declared })
      return new VbaTypeRef(declared.Name, line);
    throw new Refused($"the contract type '{type}' of '{key}', which has no classic form", line);
  }

  /// <summary>A procedure, a property's accessor too, its contracts found under its key: its name, or for a member of a class the class's name and the member's.</summary>
  /// <param name="procedure">The procedure.</param>
  /// <param name="key">Its key among the contracts.</param>
  /// <param name="contracts">The contracts.</param>
  /// <param name="outer">The names the procedure sees outside itself, or <see langword="null"/> under <c>Option Explicit</c>: a name it assigns that is none of them nor its own is a local it declares first.</param>
  /// <param name="seen">The names the procedure sees outside itself: a name it resizes that is none of them nor its own is a dynamic array it declares first.</param>
  private static VbaProcedure Procedure(VbsProcedureDecl procedure, string key, VBScriptContracts contracts, HashSet<string>? outer, HashSet<string> seen) {
    var parameters = procedure.Parameters.Select(parameter => new VbaParameter(!parameter.ByRef, false, parameter.Name,
      Contract(contracts, $"{key}.{parameter.Name}", parameter.Line), false, null, parameter.Line)).ToList();
    var isFunction = procedure.Kind is VbsProcedureKind.Function or VbsProcedureKind.PropertyGet;
    var returns = isFunction ? Contract(contracts, $"{key}.return", procedure.Line) : null;
    var body = Statements(procedure.Body);
    var own = new HashSet<string>(seen.Concat(procedure.Body.SelectMany(Locals)).Concat(procedure.Parameters.Select(parameter => parameter.Name)).Append(procedure.Name), StringComparer.OrdinalIgnoreCase);
    var resized = procedure.Body.SelectMany(Resized).Where(name => own.Add(name.Name)).Select(name => new VbaVariable(name.Name, null, true, [], name.Line)).ToList();
    if (outer is not null) {
      var known = new HashSet<string>(outer.Concat(procedure.Body.SelectMany(Locals)).Concat(procedure.Parameters.Select(parameter => parameter.Name)).Append(procedure.Name).Concat(resized.Select(variable => variable.Name)), StringComparer.OrdinalIgnoreCase);
      var undeclared = procedure.Body.SelectMany(Assigned).Where(name => known.Add(name.Name)).Select(name => new VbaVariable(name.Name, null, false, [], name.Line)).ToList();
      if (undeclared.Count > 0)
        body.Insert(0, new VbaDim(undeclared, undeclared[0].Line));
    }

    if (resized.Count > 0)
      body.Insert(0, new VbaDim(resized, resized[0].Line));
    return new VbaProcedure(procedure.IsPublic, isFunction, procedure.Name, parameters, returns, false, body, procedure.Line);
  }

  private static VbaVariable Variable(VbsDimVar variable, VbaTypeRef? type = null)
    => new(variable.Name, type, variable.IsArray && variable.UpperBounds.Count == 0, [.. variable.UpperBounds.Select(upper => new VbaBound(null, Expression(upper)))], variable.Line);

  private static List<VbaStatement> Statements(IReadOnlyList<VbsStmt> statements) => [.. statements.SelectMany(Converted)];

  /// <summary>A statement as the classic statements it is, or the unsupported one it refuses.</summary>
  private static IEnumerable<VbaStatement> Converted(VbsStmt statement) {
    try {
      return statement switch {
        VbsForEachStmt loop => ForEach(loop),
        VbsConstDecl constants => [.. constants.Constants.Select(constant => new VbaLocalConst(constant.Name, null, Constant(constant.Value), constant.Line))],
        VbsWithStmt block => With(block),
        _ => [Statement(statement)]
      };
    } catch (Refused refused) {
      return [new VbaUnsupported(refused.Construct, refused.Line)];
    }
  }

  /// <summary>The subjects of the <c>With</c> blocks the conversion is in, the innermost on top (#1881).</summary>
  [ThreadStatic]
  private static Stack<VbaExpr>? _with;

  /// <summary>
  /// <c>With subject</c> (#1881): the statements of its body, in which a member with nothing before it is
  /// one of the subject. A member of the host or of <c>Err</c>, which the frontend takes by name, is the
  /// subject as written; any other subject is evaluated once, at the <c>With</c>, into a holder of the
  /// procedure that the block declares.
  /// </summary>
  private static IEnumerable<VbaStatement> With(VbsWithStmt block) {
    var subject = Expression(block.Subject);
    var statements = new List<VbaStatement>();
    if (!ByName(block.Subject)) {
      var holder = $"plyWith{block.Line}_{block.Column}";
      statements.Add(new VbaDim([new VbaVariable(holder, null, false, [], block.Line)], block.Line));
      statements.Add(new VbaSet(new VbaName(holder, "", block.Line), subject, block.Line));
      subject = new VbaName(holder, "", block.Line);
    }

    _with ??= new();
    _with.Push(subject);
    try {
      statements.AddRange(Statements(block.Body));
    } finally {
      _with.Pop();
    }

    return statements;
  }

  /// <summary>Whether a subject is a member of <c>WScript</c> or <c>Err</c>, which the frontend takes by its name, not as a value.</summary>
  private static bool ByName(VbsExpr subject) => subject switch {
    VbsMemberExpr member => ByName(member.Target),
    VbsIdentExpr name => name.Name.Equals("WScript", StringComparison.OrdinalIgnoreCase) || name.Name.Equals("Err", StringComparison.OrdinalIgnoreCase),
    _ => false
  };

  /// <summary><c>For Each item In collection</c>: the counter and the holder of the collection declared, then the loop over it.</summary>
  private static IEnumerable<VbaStatement> ForEach(VbsForEachStmt loop) {
    var counter = $"plyEach{loop.Line}_{loop.Column}";
    var holder = $"plyIn{loop.Line}_{loop.Column}";
    return [
      new VbaDim([new VbaVariable(counter, null, false, [], loop.Line), new VbaVariable(holder, null, false, [], loop.Line)], loop.Line),
      new VbaForEach(loop.Variable, Expression(loop.Collection), Statements(loop.Body), holder, counter, loop.Line)
    ];
  }

  private static VbaStatement Statement(VbsStmt statement) => statement switch {
    VbsDimDecl dim => new VbaDim([.. dim.Variables.Select(variable => Variable(variable))], dim.Line),
    // The parser reports a ReDim without a bound, as cscript does.
    VbsReDimStmt redim
      => new VbaReDim(redim.Preserve, [.. redim.Variables.Select(variable => new VbaReDimItem(new VbaName(variable.Name, "", variable.Line), [.. variable.UpperBounds.Select(upper => new VbaBound(null, Expression(upper)))], null))], redim.Line),
    VbsEraseStmt erase => new VbaErase([new VbaName(erase.Name, "", erase.Line)], erase.Line),
    VbsAssignStmt { IsSet: true } set => new VbaSet(Expression(set.Target), Expression(set.Value), set.Line),
    VbsAssignStmt assign => new VbaAssign(Expression(assign.Target), Expression(assign.Value), assign.Line),
    VbsCallStmt call => new VbaCallStatement(Expression(call.Target), [.. call.Arguments.Select(Expression)], call.Line),
    VbsIfStmt conditional => new VbaIf([new VbaIfBranch(Expression(conditional.Condition), Statements(conditional.ThenBody)),
      .. conditional.ElseIfs.Select(branch => new VbaIfBranch(Expression(branch.Condition), Statements(branch.Body)))],
      conditional.ElseBody is null ? null : Statements(conditional.ElseBody), conditional.Line),
    VbsSelectStmt choice => new VbaSelect(Expression(choice.Expression),
      [.. choice.Cases.Select(section => new VbaCase([.. section.Expressions.Select(value => new VbaCaseClause(Expression(value), null, null))], Statements(section.Body)))],
      choice.ElseBody is null ? null : Statements(choice.ElseBody), choice.Line),
    VbsForStmt loop => new VbaFor(loop.Variable, Expression(loop.Start), Expression(loop.End), loop.Step is null ? null : Expression(loop.Step), Statements(loop.Body), loop.Line),
    VbsDoLoopStmt loop => new VbaDo(!loop.IsPostCondition, loop.IsUntil, loop.Condition is null ? null : Expression(loop.Condition), Statements(loop.Body), loop.Line),
    VbsExitStmt exit => new VbaExit(exit.Kind.ToString(), exit.Line),
    VbsOnErrorStmt onError => new VbaOnError(onError.ResumeNext ? null : "0", onError.Line),
    // What remains is what the parser has no form of; For Each is Converted's, the declarations the module's.
    _ => throw new Refused(((VbsUnsupportedStmt)statement).Construct, statement.Line)
  };

  /// <summary>
  /// The value of a constant, which the parser takes only as a literal or a number with signs before
  /// it, as cscript does (#1725); <c>Empty</c>, <c>Null</c> and <c>Nothing</c> have no classic form.
  /// </summary>
  private static VbaExpr Constant(VbsExpr value) => value switch {
    VbsIntLit or VbsFloatLit or VbsStringLit or VbsBoolLit or VbsUnaryExpr => Expression(value),
    _ => throw new Refused($"the constant value {value.GetType().Name[3..^3]}", value.Line)
  };

  private static VbaExpr Expression(VbsExpr expression) => expression switch {
    VbsIntLit integer => new VbaInteger(integer.Value, "", integer.Value.ToString(System.Globalization.CultureInfo.InvariantCulture).TrimStart('-').Length, false, integer.Line),
    VbsFloatLit real => new VbaFloat(real.Value, "", real.Line),
    VbsStringLit text => new VbaString(text.Value, text.Line),
    VbsBoolLit truth => new VbaBoolean(truth.Value, truth.Line),
    VbsEmptyLit empty => new VbaEmpty(empty.Line),
    VbsNullLit none => new VbaNull(none.Line),
    VbsNothingLit nothing => new VbaNothing(nothing.Line),
    VbsMeExpr me => new VbaMe(me.Line),
    VbsIdentExpr name => new VbaName(name.Name, "", name.Line),
    // A unary plus is its operand, as the classic parser reads it.
    VbsUnaryExpr { Op: VbsUnaryOp.Plus } plus => Expression(plus.Operand),
    VbsUnaryExpr unary => new VbaUnary(unary.Op == VbsUnaryOp.Negate ? "-" : "Not", Expression(unary.Operand), unary.Line),
    VbsBinaryExpr binary => new VbaBinary(Expression(binary.Left), Operator(binary.Op), Expression(binary.Right), binary.Line),
    VbsCallOrIndexExpr call => new VbaCall(Expression(call.Target), [.. call.Arguments.Select(Expression)], call.Line),
    VbsMemberExpr member => new VbaMember(Expression(member.Target), member.Member, member.Line),
    VbsParenExpr parenthesized => new VbaParenthesized(Expression(parenthesized.Inner), parenthesized.Line),
    // cscript refuses a member with nothing before it outside a With: "Invalid or unqualified reference".
    VbsWithExpr outside => _with is { Count: > 0 } subjects ? subjects.Peek() : throw new Refused("a member with no object before it outside a With block", outside.Line),
    _ => new VbaNew(((VbsNewExpr)expression).ClassName, expression.Line)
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
    VbsBinaryOp.Is => "Is",
    _ => "Xor"
  };

}
