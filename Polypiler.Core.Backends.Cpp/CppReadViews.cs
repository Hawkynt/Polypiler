using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The views that are only read where they are made (#3563): the source of a copy, a side of a comparison, what an
/// array is made of. Frontends write <c>a.AsSpan().CopyTo(r)</c> and <c>r.set(a)</c> as a writable view of <c>a</c>;
/// here it is a read-only one, a <c>std::span&lt;const T&gt;</c>, so that what it is made of counts as read. A memory that
/// ends where it is made (#3894) is a view as well, which shares no array.
/// </summary>
internal static class CppReadViews {

  /// <summary>A module whose views are read-only where an operation only reads them.</summary>
  /// <param name="module">The legalized module.</param>
  /// <returns>The module; one without such a view is the same one.</returns>
  public static IrModule Narrow(IrModule module) {
    var functions = module.Functions.Select(function => Block(function.Body) is var body && ReferenceEquals(body, function.Body) ? function : function with { Body = body }).ToList();
    return functions.SequenceEqual(module.Functions, ReferenceEqualityComparer.Instance) ? module : module with { Functions = functions };
  }

  /// <summary>The views an operation reads and does not keep, each with the views it is made of.</summary>
  /// <param name="operation">The operation.</param>
  public static IEnumerable<IrIntrinsic> Read(IrIntrinsic operation) => operation.Arguments.Take(ReadBy(operation.Op)).SelectMany(Views);

  /// <summary>A view with the views it is made of.</summary>
  /// <param name="operand">The view, or any other value.</param>
  public static IEnumerable<IrIntrinsic> Views(IrExpr operand) {
    for (var view = operand as IrIntrinsic; view is { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice or IrIntrinsicOp.Reinterpret }; view = view.Arguments[0] as IrIntrinsic)
      yield return view;
  }

  /// <summary>Whether elements cannot be written through a value of a type.</summary>
  /// <param name="type">The type.</param>
  public static bool IsReadOnly(IrType type) => type.Kind is IrTypeKind.ReadOnlySpan or IrTypeKind.ReadOnlyMemory;

  /// <summary>Whether an operation reads a view, or makes one nobody writes through.</summary>
  /// <param name="operation">The operation.</param>
  public static bool OnlyReads(IrIntrinsic operation) => !operation.Type.IsVolatile && !operation.Arguments.Any(argument => argument.Type.IsVolatile || argument.Type.IsPointer)
    && (operation.Op is IrIntrinsicOp.ViewLength or IrIntrinsicOp.ViewToArray or IrIntrinsicOp.ViewEqual or IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig
      || (operation.Op is IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice or IrIntrinsicOp.Reinterpret && IsReadOnly(operation.Type)));

  /// <summary>How many of its first operands an operation reads where they are views.</summary>
  private static int ReadBy(IrIntrinsicOp operation) => operation switch {
    IrIntrinsicOp.ViewEqual => 2,
    IrIntrinsicOp.ViewCopy or IrIntrinsicOp.ViewTryCopy or IrIntrinsicOp.ViewToArray or IrIntrinsicOp.ViewLength
      or IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig => 1,
    _ => 0
  };

  private static IrBlock Block(IrBlock block) => Changed(block.Statements, Statement) is { } statements ? block with { Statements = statements } : block;

  private static IrStmt Statement(IrStmt statement) {
    if (statement is IrBlock inner)
      return Block(inner);

    var (expressions, blocks) = (IrTree.Expressions(statement), IrTree.Blocks(statement));
    var (read, narrowed) = (Changed(expressions, Expression), Changed(blocks, Block));
    return read is null && narrowed is null ? statement : IrTree.With(statement, read ?? expressions, narrowed ?? blocks);
  }

  private static IrExpr Expression(IrExpr expression) {
    if (expression is IrLambda lambda)
      return Block(lambda.Body) is var body && ReferenceEquals(body, lambda.Body) ? lambda : lambda with { Body = body };

    if (Changed(IrTree.Operands(expression), Expression) is { } operands)
      expression = IrTree.With(expression, operands);
    if (expression is not IrIntrinsic operation)
      return expression;
    if (operation is { Op: IrIntrinsicOp.ViewOf, Type.IsView: true, Arguments: [IrIntrinsic { Type.IsMemory: true } memory, ..] })
      operation = Part(Spanned(memory, operation.Type), operation);
    // A read-only view reads what it is made of, wherever it goes itself.
    if (IsReadOnly(operation.Type))
      return ReadOnly(operation, false);

    var count = ReadBy(operation.Op);
    return Changed([.. operation.Arguments.Take(count)], operand => ReadOnly(operand, true)) is { } read ? operation with { Arguments = [.. read, .. operation.Arguments.Skip(count)] } : operation;
  }

  /// <summary>The part of a view an operation takes behind its first operand: all of it, or a slice.</summary>
  private static IrIntrinsic Part(IrIntrinsic view, IrIntrinsic taken) => taken.Arguments.Count == 1 ? view : new(IrIntrinsicOp.Slice, view.Type, [view, .. taken.Arguments.Skip(1)]);

  /// <summary>A memory made where it stands as the view of its elements; the view of any other one is made of it.</summary>
  private static IrIntrinsic Spanned(IrExpr memory, IrType view) => memory switch {
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [{ Type.IsMemory: false }, ..] } made => made with { Type = view },
    IrIntrinsic part => Part(Spanned(part.Arguments[0], view), part),
    _ => new(IrIntrinsicOp.ViewOf, view, [memory])
  };

  /// <summary>A view as a read-only one, down to the container it is made of; any other value, a volatile view too, as it is.</summary>
  /// <param name="value">The value.</param>
  /// <param name="isRead">Whether an operation reads it and keeps nothing of it, so that a memory may be a view.</param>
  private static IrExpr ReadOnly(IrExpr value, bool isRead) {
    if (value is not IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice or IrIntrinsicOp.Reinterpret } view || view.Type.IsVolatile)
      return value;

    if (view.Type.IsMemory && isRead)
      return ReadOnly(Spanned(view, IrType.ReadOnlySpan(view.Type.Element!)), true);

    var source = ReadOnly(view.Arguments[0], isRead);
    // A slice and a reinterpretation write where the view they are made of does: a variable keeps its type.
    if (view.Op != IrIntrinsicOp.ViewOf && !IsReadOnly(source.Type))
      return value;

    var type = view.Type.Kind switch {
      IrTypeKind.Span => IrType.ReadOnlySpan(view.Type.Element!),
      IrTypeKind.Memory => IrType.ReadOnlyMemory(view.Type.Element!),
      _ => view.Type
    };
    if (view is { Op: IrIntrinsicOp.ViewOf, Arguments.Count: 1 } && source.Type == type)
      return source;

    return type == view.Type && ReferenceEquals(source, view.Arguments[0]) ? view : view with { Type = type, Arguments = [source, .. view.Arguments.Skip(1)] };
  }

  /// <summary>Each part rewritten, or <see langword="null"/> where none changes.</summary>
  private static List<T>? Changed<T>(IReadOnlyList<T> parts, Func<T, T> rewrite) where T : class {
    var rewritten = parts.Select(rewrite).ToList();
    return rewritten.SequenceEqual(parts, ReferenceEqualityComparer.Instance) ? null : rewritten;
  }

}
