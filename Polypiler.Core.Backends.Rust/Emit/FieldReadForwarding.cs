using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust.Emit;

/// <summary>
/// A field's array saved in a variable and the field given a value made of it, <c>const saved = this.a; this.a =
/// this.a.slice();</c>: the reads of the field in that value read the variable instead, <c>this.a = saved.slice();</c>,
/// which they are while nothing in between may change the field (#2563). The variable can then take the field's array
/// out of the field, as nothing else reads the field before the store - a snapshot that is put back later, as
/// hash/shabal.js keeps its state across finalize. Only where the statements in between declare variables of
/// values that read variables, constants and fields, or store such values into the object's other fields, and the object is a variable nothing assigns there.
/// </summary>
internal static class FieldReadForwarding {

  /// <summary>The module with the reads of saved fields forwarded to the variables that saved them.</summary>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var functions = module.Functions.Select(function => function with { Body = Block(function.Body) }).ToList();
    return functions.Zip(module.Functions).All(pair => ReferenceEquals(pair.First.Body, pair.Second.Body)) ? module : module with { Functions = functions };
  }

  private static IrBlock Block(IrBlock block) {
    var statements = block.Statements.Select(statement => {
      var blocks = statement is IrBlock nested ? [nested] : IrTree.Blocks(statement);
      return blocks.Count == 0 ? statement
        : statement is IrBlock inner ? Block(inner)
        : IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(Block)]);
    }).ToList();

    for (var index = 0; index < statements.Count; ++index) {
      if (statements[index] is not IrDeclare { Local: { Type.IsArray: true } saved, Initializer: IrFieldLoad { Target: IrLocalRef { Local: var owner } } load })
        continue;

      for (var next = index + 1; next < statements.Count; ++next) {
        if (statements[next] is IrFieldStore { Target: IrLocalRef { Local: var target }, Field: var field, Value: var value } && ReferenceEquals(target, owner) && field == load.Field) {
          if (Reads(value) && IrTree.Nodes(value).Any(node => node is IrFieldLoad read && read.Field == field && read.Target is IrLocalRef { Local: var reader } && ReferenceEquals(reader, owner)))
            statements[next] = ((IrFieldStore)statements[next]) with { Value = Forwarded(value, owner, field, saved) };
          break;
        }

        // Only declarations of values that read and compute, and stores of such values into other fields of the object:
        // nothing that may change the field, the object or the variable.
        var passes = statements[next] switch {
          IrDeclare { Local: var declared, Initializer: { } initializer } => !ReferenceEquals(declared, owner) && !ReferenceEquals(declared, saved) && Pure(initializer),
          IrFieldStore { Target: IrLocalRef { Local: var other }, Field: var stored, Value: var written } => ReferenceEquals(other, owner) && stored != load.Field && Pure(written),
          _ => false
        };
        if (!passes)
          break;
      }
    }

    return statements.SequenceEqual(block.Statements, ReferenceEqualityComparer.Instance) ? block : new IrBlock(statements);
  }

  /// <summary>
  /// Whether an expression reads before anything it calls runs: one that only reads and computes, or one call given such
  /// values, <c>slice(this.a, 0, n)</c>, which reads the field before the function may change it.
  /// </summary>
  private static bool Reads(IrExpr value) => Pure(value) || value is IrCall call && call.Arguments.All(Pure);

  /// <summary>Whether an expression only reads variables, constants and fields and computes with them, also through intrinsics, none of which gives a field another value.</summary>
  private static bool Pure(IrExpr expression) => IrTree.Nodes(expression).All(node => node is IrLocalRef or IrConst or IrFieldLoad or IrConvert or IrBinary or IrUnary or IrIntrinsic);

  /// <summary>An expression with the reads of a field of an object the reads of the variable that saved it.</summary>
  private static IrExpr Forwarded(IrExpr value, IrLocal owner, IrField field, IrLocal saved)
    => AliasSpecialization.Rewrite(new IrBlock([new IrExprStmt(value)]), node => node is IrFieldLoad read && read.Field == field
        && read.Target is IrLocalRef { Local: var reader } && ReferenceEquals(reader, owner) ? new IrLocalRef(saved) : node).Statements[0] is IrExprStmt { Expression: var rewritten }
      ? rewritten : value;

}
