using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Python.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Python;

public static partial class PythonEmitter {

  private sealed partial class Writer {

    /// <summary>The class a view - a span or a memory - is an object of, which the module then declares.</summary>
    private string ViewClass() {
      this._helpers.Add(PythonHelpers.View);
      return PythonHelpers.View;
    }

    /// <summary>The class a pointer is an object of, which the module then declares.</summary>
    private string PointerClass() {
      this._helpers.Add(PythonHelpers.Pointer);
      return PythonHelpers.Pointer;
    }

    /// <summary>An empty view, the default of a field of a memory type.</summary>
    private PyExpression EmptyView(IrType type) => new PyCall(Name(this.ViewClass()), [new PyList([]), Integer(0), Integer(0)]);

    /// <summary>
    /// The span parameters of the module's functions that need no view, by the function and the position,
    /// each with whether the function, or one it hands the span to, writes to it.
    /// </summary>
    private Dictionary<(string Function, int Index), bool> _plainViews = [];

    /// <summary>
    /// The span parameters a function only measures, reads and writes by index, or hands to such a
    /// parameter of another function: whatever has a length and elements serves for them, and only a
    /// part of a span or its bytes as another type need a view. A parameter handed on counts until the
    /// function it goes to turns out to need one.
    /// </summary>
    private static Dictionary<(string Function, int Index), bool> PlainViews(IrModule module) {
      var functions = module.Functions.DistinctBy(function => function.Name).ToDictionary(function => function.Name, StringComparer.Ordinal);
      var spans = functions.Values.SelectMany(function => function.Parameters.Select((parameter, index) => (Function: function, Parameter: parameter, Key: (function.Name, index))))
        .Where(span => span.Parameter.Type.IsView).ToList();
      var plain = spans.Select(span => span.Key).ToHashSet();
      while (plain.RemoveWhere(key => !IsPlainView(functions[key.Name], functions[key.Name].Parameters[key.index], plain)) > 0) { }

      var written = new HashSet<(string, int)>();
      while (spans.Count(span => !written.Contains(span.Key) && IsWrittenTo(span.Function, span.Parameter, written) && written.Add(span.Key)) > 0) { }

      return plain.ToDictionary(key => ((string, int))key, key => written.Contains(key));
    }

    private static bool IsPlainView(IrFunction function, IrLocal parameter, HashSet<(string, int)> plain) {
      var nodes = IrTree.Nodes(function.Body).ToList();
      var uses = Stores(function.Body).Count(store => IsLocal(store.Array, parameter)) + nodes.Sum(node => node switch {
        IrArrayLoad load when IsLocal(load.Array, parameter) => 1,
        IrIntrinsic { Op: IrIntrinsicOp.ViewLength } length when IsLocal(length.Arguments[0], parameter) => 1,
        IrCall call => call.Arguments.Where((argument, index) => IsLocal(argument, parameter) && plain.Contains((call.Function, index))).Count(),
        _ => 0
      });
      return uses == nodes.Count(node => IsLocal(node, parameter)) && !Written(function.Body, parameter);
    }

    private static bool IsWrittenTo(IrFunction function, IrLocal parameter, HashSet<(string, int)> written)
      => Stores(function.Body).Any(store => IsLocal(store.Array, parameter)) || IrTree.Nodes(function.Body).Any(node => node switch {
        IrStep { Target: IrArrayLoad load } => IsLocal(load.Array, parameter),
        IrCall call => call.Arguments.Where((argument, index) => IsLocal(argument, parameter) && written.Contains((call.Function, index))).Any(),
        _ => false
      });

    private static bool IsLocal(IrExpr expression, IrLocal local) => expression is IrLocalRef { Local: var read } && read == local;

    /// <summary>The writes to elements within a statement; a lambda cannot capture a span, so its body holds none to one.</summary>
    private static IEnumerable<IrStore> Stores(IrStmt statement)
      => statement is IrStore store ? [store] : (statement is IrBlock block ? block.Statements : IrTree.Blocks(statement)).SelectMany(Stores);

    /// <summary>
    /// The type of a parameter. A span that needs no view is what a caller has: <c>bytes</c>, which is
    /// also the annotation for a <c>bytearray</c>, a <c>bytearray</c> where the function writes to it,
    /// and a list for elements of any other type.
    /// </summary>
    private PyExpression ParameterAnnotation(IrFunction function, int index) {
      var type = function.Parameters[index].Type;
      if (!this._plainViews.TryGetValue((function.Name, index), out var written))
        return this.Annotation(type);

      return IsByte(type.Element!) ? new PyName(written ? "bytearray" : "bytes") : new PySubscript(new PyName("list"), this.Annotation(type.Element!));
    }

    /// <summary>What a caller may pass for the span parameters of a function that need no view, for its documentation; <see langword="null"/> where it has none.</summary>
    private string? PlainViewText(IrFunction function) {
      var texts = function.Parameters.Select((parameter, index) => {
        if (!this._plainViews.TryGetValue((function.Name, index), out var written))
          return null;

        var kinds = !IsByte(parameter.Type.Element!) ? "a list" : written ? "a bytearray, a list" : "bytes, a bytearray, a list";
        return $"{this.LocalName(parameter)}: {kinds} or a view of one{(written ? ", which is written to" : "")}.";
      }).OfType<string>().ToList();
      return texts.Count == 0 ? null : string.Join(" ", texts);
    }

    private static bool IsByte(IrType type) => type is { Kind: IrTypeKind.U8, IsEnum: false };

    /// <summary>The <c>struct</c> format letter of a number type, little-endian sizes: <c>b B h H i I q Q f d</c>.</summary>
    private static string Format(IrType type) => type.Kind switch {
      IrTypeKind.I8 => "b",
      IrTypeKind.U8 => "B",
      IrTypeKind.I16 => "h",
      IrTypeKind.U16 => "H",
      IrTypeKind.I32 => "i",
      IrTypeKind.U32 => "I",
      IrTypeKind.I64 => "q",
      IrTypeKind.U64 => "Q",
      IrTypeKind.F32 => "f",
      IrTypeKind.F64 => "d",
      _ => "?"
    };

    /// <summary>
    /// The operations on arrays and views. A view is a <c>_PlyView</c> of an array, a first index and a
    /// length, which checks every index against its own length; a view of the bytes of another type is a
    /// <c>_PlyView</c> that reads and writes them with <c>struct</c>. Copies go through a slice of the
    /// source, which is a new list, so overlapping ranges are safe; the endian accesses read and write the
    /// bytes with <c>int.from_bytes</c>, <c>int.to_bytes</c> and <c>struct</c>, after the range is checked.
    /// </summary>
    private PyExpression? ViewOperation(IrIntrinsic intrinsic) {
      var arguments = intrinsic.Arguments;
      PyExpression Arg(int index) => this.Expression(arguments[index]);
      switch (intrinsic.Op) {
        case IrIntrinsicOp.ArrayCopy:
          return this.Helper(PythonHelpers.ArrayCopy, Arg(0), Arg(1), Arg(2), Arg(3), Arg(4));
        case IrIntrinsicOp.ArrayFill:
          return this.Helper(PythonHelpers.ArrayFill, Arg(0), Arg(1));
        case IrIntrinsicOp.ArrayClear:
          return this.Helper(PythonHelpers.ArrayFill, Arg(0), this.FieldDefault(arguments[0].Type.Element!));
        case IrIntrinsicOp.ViewOf:
          this.ViewClass();
          return this.Helper(PythonHelpers.ViewOf, [.. arguments.Select(this.Expression)]);
        case IrIntrinsicOp.Slice:
          this.ViewClass();
          return this.Helper(PythonHelpers.ViewOf, [.. arguments.Select(this.Expression)]);
        case IrIntrinsicOp.ViewLength:
          return new PyCall(Name("len"), [Arg(0)]);
        case IrIntrinsicOp.StackAlloc when !intrinsic.Type.IsPointer:
          var element = intrinsic.Type.Element!;
          var length = this.NonNegative(arguments[0]) ? Arg(0) : this.Helper(PythonHelpers.Length, Arg(0));
          var zeros = Binary(new PyList([this.FieldDefault(element)]), "*", length);
          return this.Helper(PythonHelpers.ViewOf, zeros);
        case IrIntrinsicOp.ViewCopy:
          return this.Helper(PythonHelpers.ViewCopy, Arg(0), Arg(1), new PyBool(false));
        case IrIntrinsicOp.ViewTryCopy:
          return this.Helper(PythonHelpers.ViewCopy, Arg(0), Arg(1), new PyBool(true));
        case IrIntrinsicOp.ViewFill:
          return this.Helper(PythonHelpers.ArrayFill, Arg(0), Arg(1));
        case IrIntrinsicOp.ViewEqual:
          return this.Helper(arguments[0].Type.Element!.IsFloat ? PythonHelpers.ViewEqualFloat : PythonHelpers.ViewEqual, Arg(0), Arg(1));
        case IrIntrinsicOp.ViewToArray:
          return new PyCall(Name("list"), [Arg(0)]);
        case IrIntrinsicOp.Reinterpret:
          this.ViewClass();
          var from = arguments[0].Type.Element!;
          var to = intrinsic.Type.Element!;
          return this.Helper(PythonHelpers.Reinterpret, Arg(0), new PyString(Format(from)), new PyString(Format(to)));
        case IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig:
          return this.Load(intrinsic.Type, Arg(0), Arg(1), intrinsic.Op == IrIntrinsicOp.LoadLittle);
        case IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig:
          return this.Store(arguments[2].Type, Arg(0), Arg(1), Arg(2), intrinsic.Op == IrIntrinsicOp.StoreLittle);
        default:
          return null;
      }
    }

    /// <summary>
    /// An endian load from a byte array or view: <c>int.from_bytes(bytes, "little")</c> of the bytes
    /// the range check gives, <c>signed=True</c> for a signed type, or <c>struct.unpack</c> of a float.
    /// </summary>
    private PyExpression Load(IrType type, PyExpression buffer, PyExpression offset, bool little) {
      var bytes = this.Helper(PythonHelpers.Bytes, buffer, offset, Integer(type.Size));
      if (type.IsFloat)
        return new PySubscript(Struct("unpack", new PyString((little ? "<" : ">") + Format(type)), bytes), Integer(0));

      var call = new PyCall(new PyAttribute(Name("int"), "from_bytes"), [bytes, new PyString(little ? "little" : "big")]);
      return type.IsSigned ? call with { Keywords = [new("signed", new PyBool(true))] } : call;
    }

    /// <summary>An endian store into a byte array or view: the bytes of <c>int.to_bytes</c>, or of <c>struct.pack</c> of a float, put in after the range check.</summary>
    private PyExpression Store(IrType type, PyExpression buffer, PyExpression offset, PyExpression value, bool little) {
      PyExpression bytes;
      if (type.IsFloat) {
        bytes = Struct("pack", new PyString((little ? "<" : ">") + Format(type)), value);
      } else {
        var call = new PyCall(new PyAttribute(value, "to_bytes"), [Integer(type.Size), new PyString(little ? "little" : "big")]);
        bytes = type.IsSigned ? call with { Keywords = [new("signed", new PyBool(true))] } : call;
      }

      return this.Helper(PythonHelpers.PutBytes, buffer, offset, bytes);
    }

  }

}
