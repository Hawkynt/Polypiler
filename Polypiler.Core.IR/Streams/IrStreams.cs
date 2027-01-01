using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>What a stream may be used for (#378): the capabilities its type states, spelled <c>r</c>, <c>w</c>, <c>s</c> and <c>l</c>.</summary>
[Flags]
public enum IrStreamCapabilities {

  /// <summary>Nothing but flushing and closing.</summary>
  None = 0,

  /// <summary><c>r</c>: values are read from it.</summary>
  Read = 1,

  /// <summary><c>w</c>: values are written to it.</summary>
  Write = 2,

  /// <summary><c>s</c>: its position is read and set.</summary>
  Seek = 4,

  /// <summary><c>l</c>: its length is known.</summary>
  Length = 8,

  /// <summary>Every capability, <c>rwsl</c>.</summary>
  All = Read | Write | Seek | Length

}

/// <summary>
/// The streams of #378 (<c>docs/reference/streams.md</c>): the type <c>stream&lt;T, caps&gt;</c>
/// (<see cref="IrType.Stream"/>) and its operations, which need the capabilities
/// <see cref="Requires"/> names. The verifier holds every operation to them; the interpreter runs a stream
/// as an <see cref="IrStreamModel"/>.
/// </summary>
public static class IrStreams {

  /// <summary>The operations on streams.</summary>
  public static IReadOnlyList<IrIntrinsicOp> Operations { get; } = [
    IrIntrinsicOp.StreamOver, IrIntrinsicOp.StreamRead, IrIntrinsicOp.StreamReadExact, IrIntrinsicOp.StreamWrite, IrIntrinsicOp.StreamSeek,
    IrIntrinsicOp.StreamPos, IrIntrinsicOp.StreamLen, IrIntrinsicOp.StreamFlush, IrIntrinsicOp.StreamClose, IrIntrinsicOp.StreamRestrict
  ];

  /// <summary>The letters of the capabilities, in the order a type spells them.</summary>
  private static readonly (IrStreamCapabilities Capability, char Letter)[] _letters = [
    (IrStreamCapabilities.Read, 'r'), (IrStreamCapabilities.Write, 'w'), (IrStreamCapabilities.Seek, 's'), (IrStreamCapabilities.Length, 'l')
  ];

  /// <summary>The capabilities an operation needs of the stream it works on: <c>r</c> to read, <c>w</c> to write, <c>s</c> to seek or read the position, <c>l</c> for the length, none to flush, close, restrict or make one.</summary>
  /// <param name="op">An operation of <see cref="Operations"/>.</param>
  /// <returns>The capabilities.</returns>
  /// <exception cref="ArgumentOutOfRangeException">The operation is none on streams.</exception>
  public static IrStreamCapabilities Requires(IrIntrinsicOp op) => op switch {
    IrIntrinsicOp.StreamRead or IrIntrinsicOp.StreamReadExact => IrStreamCapabilities.Read,
    IrIntrinsicOp.StreamWrite => IrStreamCapabilities.Write,
    IrIntrinsicOp.StreamSeek or IrIntrinsicOp.StreamPos => IrStreamCapabilities.Seek,
    IrIntrinsicOp.StreamLen => IrStreamCapabilities.Length,
    IrIntrinsicOp.StreamOver or IrIntrinsicOp.StreamFlush or IrIntrinsicOp.StreamClose or IrIntrinsicOp.StreamRestrict => IrStreamCapabilities.None,
    _ => throw new ArgumentOutOfRangeException(nameof(op), op, "The operation is none on streams.")
  };

  /// <summary>The capabilities a stream over a view can have: all four over a writable view, all but writing over a read-only one.</summary>
  /// <param name="view">The type of the view.</param>
  /// <returns>The capabilities.</returns>
  public static IrStreamCapabilities Over(IrType view) {
    ArgumentNullException.ThrowIfNull(view);
    return view.Kind == IrTypeKind.Span ? IrStreamCapabilities.All : IrStreamCapabilities.All & ~IrStreamCapabilities.Write;
  }

  /// <summary>The letters of a set of capabilities, <c>rwsl</c> in this order; empty for none.</summary>
  /// <param name="capabilities">The capabilities.</param>
  /// <returns>The letters.</returns>
  public static string Letters(IrStreamCapabilities capabilities)
    => new([.. _letters.Where(entry => capabilities.HasFlag(entry.Capability)).Select(entry => entry.Letter)]);

  /// <summary>The name of a stream type: <c>stream&lt;u8, rsl&gt;</c>, or <c>stream&lt;u8&gt;</c> without capabilities.</summary>
  internal static string Spell(IrType stream)
    => stream.Capabilities == IrStreamCapabilities.None ? $"stream<{stream.Element}>" : $"stream<{stream.Element}, {Letters(stream.Capabilities)}>";

  /// <summary>Whether an operation works on a stream, makes one or takes one: never free of effects (<see cref="IrPurity"/>), and the worst case of <see cref="IrEffects"/>.</summary>
  /// <param name="intrinsic">The operation.</param>
  /// <returns><see langword="true"/> when the result or an argument is a stream.</returns>
  public static bool Touches(IrIntrinsic intrinsic) {
    ArgumentNullException.ThrowIfNull(intrinsic);
    return intrinsic.Type.IsStream || intrinsic.Arguments.Any(argument => argument.Type.IsStream);
  }

  /// <summary>Whether a function uses a stream, which a backend without a form of streams refuses.</summary>
  /// <param name="function">The function.</param>
  /// <returns><see langword="true"/> when a parameter, a local, the result or a node is a stream, or a node is an operation on streams.</returns>
  public static bool Uses(IrFunction function) {
    ArgumentNullException.ThrowIfNull(function);
    return function.ReturnType.IsStream || function.Parameters.Concat(function.Locals).Any(local => local.Type.IsStream)
      || IrTree.Nodes(function.Body).Any(node => node.Type.IsStream || node is IrIntrinsic intrinsic && Operations.Contains(intrinsic.Op));
  }

  /// <summary>The names of the functions of a module that <see cref="Uses"/> names.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The names, empty when the module has no stream.</returns>
  public static IReadOnlyList<string> Of(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    return [.. module.Functions.Where(Uses).Select(function => function.Name)];
  }

  /// <summary>
  /// The typing rules of the operations on streams; <see langword="null"/> for another operation. They
  /// take the shapes alone - a stream where a stream goes, a view where a view goes - so that a missing
  /// capability and values of another type are reported as such (PLY0170, PLY0171), not as ill-typed IR.
  /// </summary>
  internal static bool? Accepts(IrIntrinsicOp op, IrType result, IReadOnlyList<IrType> arguments) => op switch {
    IrIntrinsicOp.StreamOver => result.IsStream && result.Element!.IsNumeric && arguments is [{ IsView: true }],
    IrIntrinsicOp.StreamRead => result == IrType.I64 && arguments is [{ IsStream: true }, { Kind: IrTypeKind.Span }],
    IrIntrinsicOp.StreamReadExact => result == IrType.Void && arguments is [{ IsStream: true }, { Kind: IrTypeKind.Span }],
    IrIntrinsicOp.StreamWrite => result == IrType.Void && arguments is [{ IsStream: true }, { IsView: true }],
    IrIntrinsicOp.StreamSeek => result == IrType.Void && arguments is [{ IsStream: true }, var position] && position == IrType.I64,
    IrIntrinsicOp.StreamPos or IrIntrinsicOp.StreamLen => result == IrType.U64 && arguments is [{ IsStream: true }],
    IrIntrinsicOp.StreamFlush or IrIntrinsicOp.StreamClose => result == IrType.Void && arguments is [{ IsStream: true }],
    IrIntrinsicOp.StreamRestrict => result.IsStream && arguments is [{ IsStream: true }],
    _ => null
  };

}
