using System;
using System.Collections.Generic;

namespace Polypiler.Core.IR;

public static partial class IrInterpreter {

  /// <summary>The elements of an array of the host as a <see cref="MemoryStreamModel"/> reads and writes them: by index, as the interpreter carries their values.</summary>
  /// <param name="backing">The array.</param>
  /// <param name="element">The type of its elements, a number type.</param>
  /// <returns>How to read and write an element, and how many there are.</returns>
  /// <exception cref="ArgumentException">The array does not hold values of the type.</exception>
  internal static (Func<int, object> Get, Action<int, object> Set, int Length) ElementsOf(Array backing, IrType element) {
    ArgumentNullException.ThrowIfNull(element);
    if (!element.IsNumeric || TypeOf(backing.GetType()) != IrType.Array(element))
      throw new ArgumentException($"The array is no array of {element}.", nameof(backing));

    return Elements(View.Of(backing, element));
  }

  private static (Func<int, object> Get, Action<int, object> Set, int Length) Elements(View view) => (view.Get, view.Set, view.Length);

  /// <summary>A stream taken across the boundary: a model of the stream's type of values that has every capability the type states, or <see langword="null"/>.</summary>
  private static IrStreamModel? AcceptedStream(IrType type, object? value)
    => value is IrStreamModel model && model.Element == type.Element && (model.Capabilities & type.Capabilities) == type.Capabilities ? model : null;

  /// <summary>An operation on a stream (#378), on the values of its arguments; <c>docs/reference/streams.md</c>.</summary>
  private static object? Streams(IrIntrinsic intrinsic, object[] arguments) {
    if (intrinsic.Op == IrIntrinsicOp.StreamOver) {
      var source = AsView(arguments[0], intrinsic.Arguments[0].Type);
      var (get, set, length) = Elements(source);
      return new MemoryStreamModel(get, set, length, source.Element, intrinsic.Arguments[0].Type.Kind == IrTypeKind.Span);
    }

    var stream = (IrStreamModel)arguments[0];
    switch (intrinsic.Op) {
      case IrIntrinsicOp.StreamRead:
        return (long)Read(stream, (View)arguments[1]);
      case IrIntrinsicOp.StreamReadExact:
        var target = (View)arguments[1];
        for (var filled = 0; filled < target.Length;) {
          var count = Read(stream, target.Part(filled, target.Length - filled));
          if (count == 0)
            throw new IrTrapException(IrTrap.InvalidOperation);

          filled += count;
        }

        return null;
      case IrIntrinsicOp.StreamWrite:
        var values = AsView(arguments[1], intrinsic.Arguments[1].Type);
        var written = new List<object>(values.Length);
        for (var index = 0; index < values.Length; ++index)
          written.Add(values.Get(index));

        stream.Write(written);
        return null;
      case IrIntrinsicOp.StreamSeek:
        stream.Seek((long)arguments[1]);
        return null;
      case IrIntrinsicOp.StreamPos:
        return stream.Position;
      case IrIntrinsicOp.StreamLen:
        return stream.Length;
      case IrIntrinsicOp.StreamFlush:
        stream.Flush();
        return null;
      case IrIntrinsicOp.StreamClose:
        stream.Close();
        return null;
      default:
        // StreamRestrict: the same stream, as a type of fewer capabilities.
        return stream;
    }
  }

  /// <summary>One read into a view: at most as many values as it has, each stored in its element.</summary>
  private static int Read(IrStreamModel stream, View target) {
    var buffer = new object[target.Length];
    var count = stream.Read(buffer);
    for (var index = 0; index < count; ++index)
      target.Set(index, buffer[index]);

    return count;
  }

}
