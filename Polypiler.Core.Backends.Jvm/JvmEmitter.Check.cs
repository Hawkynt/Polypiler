using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

public static partial class JvmEmitter {

  private sealed partial class ModuleEmitter {

    /// <summary>Validates all declarations, constructs, and intrinsics in the module without emitting bytecode.</summary>
    public IReadOnlyList<Diagnostic> CheckOnly() {
      var problems = new List<Diagnostic>();
      foreach (var typeDecl in this._module.Types)
        if (typeDecl is not (IrStructType or IrClassType or IrEnumType or IrInterfaceType))
          problems.Add(UnsupportedType.At($"declared type '{typeDecl.Name}' ({typeDecl.GetType().Name}) is not supported by the JVM backend"));

      foreach (var global in this._module.Globals)
        if (global.Initializer is { } init)
          CheckExpr(init, problems);

      foreach (var function in this._module.Functions)
        CheckStmt(function.Body, problems);

      return problems;
    }

    private static void CheckStmt(IrStmt stmt, List<Diagnostic> problems) {
      switch (stmt) {
        case IrBlock block:
          foreach (var child in block.Statements)
            CheckStmt(child, problems);
          break;
        case IrDeclare decl:
          if (decl.Initializer is { } init)
            CheckExpr(init, problems);
          break;
        case IrAssign assign:
          CheckExpr(assign.Value, problems);
          break;
        case IrGlobalAssign assign:
          CheckExpr(assign.Value, problems);
          break;
        case IrStore store:
          CheckExpr(store.Array, problems);
          CheckExpr(store.Index, problems);
          CheckExpr(store.Value, problems);
          break;
        case IrFieldStore store:
          CheckExpr(store.Target, problems);
          CheckExpr(store.Value, problems);
          break;
        case IrExprStmt exprStmt:
          CheckExpr(exprStmt.Expression, problems);
          break;
        case IrWriteLine write:
          CheckExpr(write.Value, problems);
          break;
        case IrIf conditional:
          CheckExpr(conditional.Condition, problems);
          CheckStmt(conditional.Then, problems);
          if (conditional.Else is { } otherwise)
            CheckStmt(otherwise, problems);
          break;
        case IrWhile loop:
          CheckExpr(loop.Condition, problems);
          CheckStmt(loop.Body, problems);
          break;
        case IrDoWhile loop:
          CheckStmt(loop.Body, problems);
          CheckExpr(loop.Condition, problems);
          break;
        case IrFor loop:
          CheckExpr(loop.Condition, problems);
          CheckStmt(loop.Body, problems);
          CheckStmt(loop.Step, problems);
          break;
        case IrSwitch choice:
          CheckExpr(choice.Value, problems);
          foreach (var section in choice.Sections)
            CheckStmt(section.Body, problems);
          break;
        case IrBreak or IrContinue or IrRethrow or IrYieldBreak:
          break;
        case IrReturn ret:
          if (ret.Value is { } val)
            CheckExpr(val, problems);
          break;
        case IrThrow thrown:
          CheckExpr(thrown.Exception, problems);
          break;
        case IrTry attempt:
          CheckStmt(attempt.Body, problems);
          foreach (var clause in attempt.Catches) {
            if (clause.Filter is { } filter)
              CheckExpr(filter, problems);
            CheckStmt(clause.Body, problems);
          }

          if (attempt.Finally is { } cleanup)
            CheckStmt(cleanup, problems);
          break;
        case IrUsing scope:
          CheckExpr(scope.Initializer, problems);
          CheckStmt(scope.Body, problems);
          break;
        case IrForEachCollection loop:
          CheckExpr(loop.Collection, problems);
          CheckStmt(loop.Body, problems);
          break;
        case IrYield produced:
          CheckExpr(produced.Value, problems);
          break;
        case IrYieldFrom delegated:
          CheckExpr(delegated.Sequence, problems);
          break;
        case IrForEachSequence loop:
          CheckExpr(loop.Sequence, problems);
          CheckStmt(loop.Body, problems);
          break;
        default:
          problems.Add(UnsupportedConstruct.At($"statement '{stmt.GetType().Name}' is not supported by the JVM backend"));
          break;
      }
    }

    private static void CheckExpr(IrExpr expr, List<Diagnostic> problems) {
      switch (expr) {
        case IrConst or IrBigConst or IrStrConst or IrConstRef or IrLocalRef or IrGlobalRef or IrNull or IrNone or IrStructDefault or IrFunctionRef:
          break;
        case IrUnary unary:
          CheckExpr(unary.Operand, problems);
          break;
        case IrBinary binary:
          CheckExpr(binary.Left, problems);
          CheckExpr(binary.Right, problems);
          // The verifier lets a union be an operand of == and != only.
          if (binary.Left.Type.UnionType is { } union && !union.Members.All(IsComparableMember))
            problems.Add(UnsupportedConstruct.At($"== of {binary.Left.Type} is not supported by the JVM backend"));
          break;
        case IrVariantOf made:
          if (made.Value is { } payload)
            CheckExpr(payload, problems);
          break;
        case IrVariantTagOf tag:
          CheckExpr(tag.Value, problems);
          break;
        case IrVariantValue read:
          CheckExpr(read.Value, problems);
          break;
        case IrUnionOf made:
          CheckExpr(made.Value, problems);
          break;
        case IrUnionTagOf tag:
          CheckExpr(tag.Value, problems);
          break;
        case IrUnionValue read:
          CheckExpr(read.Value, problems);
          break;
        case IrConvert conv:
          CheckExpr(conv.Operand, problems);
          break;
        case IrConditional choice:
          CheckExpr(choice.Condition, problems);
          CheckExpr(choice.WhenTrue, problems);
          CheckExpr(choice.WhenFalse, problems);
          break;
        case IrArrayLoad load:
          CheckExpr(load.Array, problems);
          CheckExpr(load.Index, problems);
          break;
        case IrArrayLength length:
          CheckExpr(length.Array, problems);
          break;
        case IrNewArray create:
          CheckExpr(create.Length, problems);
          break;
        case IrCall call:
          foreach (var arg in call.Arguments)
            CheckExpr(arg, problems);
          break;
        case IrForeignCall foreignCall:
          foreach (var arg in foreignCall.Arguments)
            CheckExpr(arg, problems);
          break;
        case IrStep step:
          CheckExpr(step.Target, problems);
          break;
        case IrBind bind:
          CheckExpr(bind.Value, problems);
          break;
        case IrIsNull isNull:
          CheckExpr(isNull.Value, problems);
          break;
        case IrSome some:
          CheckExpr(some.Value, problems);
          break;
        case IrIsNone isNone:
          CheckExpr(isNone.Value, problems);
          break;
        case IrUnwrap unwrap:
          CheckExpr(unwrap.Value, problems);
          break;
        case IrCoalesce coalesce:
          CheckExpr(coalesce.Value, problems);
          CheckExpr(coalesce.Fallback, problems);
          break;
        case IrStructNew create:
          foreach (var arg in create.Arguments)
            CheckExpr(arg, problems);
          break;
        case IrStructEquals eq:
          CheckExpr(eq.Left, problems);
          CheckExpr(eq.Right, problems);
          break;
        case IrNew created:
          foreach (var arg in created.Arguments)
            CheckExpr(arg, problems);
          break;
        case IrMethodCall call:
          if (call.Target is { } target)
            CheckExpr(target, problems);
          foreach (var arg in call.Arguments)
            CheckExpr(arg, problems);
          break;
        case IrFieldLoad load:
          CheckExpr(load.Target, problems);
          break;
        case IrReferenceEquals eq:
          CheckExpr(eq.Left, problems);
          CheckExpr(eq.Right, problems);
          break;
        case IrTypeTest test:
          CheckExpr(test.Value, problems);
          break;
        case IrCast cast:
          CheckExpr(cast.Value, problems);
          break;
        case IrAsCast cast:
          CheckExpr(cast.Value, problems);
          break;
        case IrGenericEquals eq:
          CheckExpr(eq.Left, problems);
          CheckExpr(eq.Right, problems);
          break;
        case IrGenericCompare cmp:
          CheckExpr(cmp.Left, problems);
          CheckExpr(cmp.Right, problems);
          break;
        case IrLambda lambda:
          CheckStmt(lambda.Body, problems);
          break;
        case IrBoundMethod bound:
          if (bound.Receiver is { } recv)
            CheckExpr(recv, problems);
          break;
        case IrInvoke invoke:
          CheckExpr(invoke.Callee, problems);
          foreach (var arg in invoke.Arguments)
            CheckExpr(arg, problems);
          break;
        case IrCollection col:
          foreach (var arg in col.Arguments)
            CheckExpr(arg, problems);
          break;
        case IrArraySequence seq:
          CheckExpr(seq.Array, problems);
          break;
        case IrAsync asyncOp:
          foreach (var arg in asyncOp.Arguments)
            CheckExpr(arg, problems);
          break;
        case IrAwait awaited:
          CheckExpr(awaited.Operand, problems);
          break;
        case IrThrowExpression thrown:
          CheckExpr(thrown.Exception, problems);
          break;
        case IrHost operation:
          foreach (var arg in operation.Arguments)
            CheckExpr(arg, problems);
          if (!IsSupportedHostOperation(operation.Op))
            problems.Add(UnsupportedConstruct.At($"host operation '{IrHostOperations.Name(operation.Op)}' is not supported by the JVM backend"));
          break;
        case IrIntrinsic intrinsic:
          foreach (var arg in intrinsic.Arguments)
            CheckExpr(arg, problems);
          if (!IsSupportedIntrinsic(intrinsic))
            problems.Add(UnsupportedIntrinsic.At($"intrinsic '{intrinsic.Op}' is not supported by the JVM backend"));
          else if (intrinsic.Op == IrIntrinsicOp.RegexTest && RegexTables(intrinsic) is null)
            problems.Add(UnsupportedIntrinsic.At("a regular expression with too many states is not supported by the JVM backend"));
          break;
        default:
          problems.Add(UnsupportedConstruct.At($"expression '{expr.GetType().Name}' is not supported by the JVM backend"));
          break;
      }
    }

  }

}
