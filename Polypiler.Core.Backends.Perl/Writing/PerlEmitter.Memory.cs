using System;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Perl;

public static partial class PerlEmitter {

  private sealed partial class Writer {

    private bool IsStringBytes(IrType type)
      => type.IsArray && type.Element?.Representation == IrType.U8 && this._profile.ByteStorage == PerlByteStorage.String;

    private string EmitNewArray(IrNewArray array) {
      var len = this.EmitExpr(array.Length);
      var elem = array.Type.Element!;
      if (this.IsStringBytes(array.Type))
        return $"do {{ my $_n = {len}; die \"Overflow: negative array length\\n\" if $_n < 0; my $_b = \"\\0\" x $_n; \\$_b }}";
      if (elem.IsStruct)
        return $"do {{ my $_n = {len}; die \"Overflow: negative array length\\n\" if $_n < 0; [ map {{ {this.DefaultValue(elem)} }} 1 .. $_n ] }}";
      return $"do {{ my $_n = {len}; die \"Overflow: negative array length\\n\" if $_n < 0; [ ({this.DefaultValue(elem)}) x $_n ] }}";
    }

    private string EmitArrayLength(IrArrayLength length) {
      var arr = this.EmitExpr(length.Array);
      return this.IsStringBytes(length.Array.Type)
        ? $"length(${{{arr}}})"
        : $"scalar(@{{{Deref(arr)}}})";
    }

    private string EmitArrayLoad(IrArrayLoad load) {
      var arr = this.EmitExpr(load.Array);
      var idx = this.EmitExpr(load.Index);
      if (load.Array.Type.IsView)
        return $"do {{ my ($_v, $_i) = ({arr}, {idx}); die \"IndexOutOfRange: index $_i\\n\" if $_i < 0 || $_i >= $_v->[2]; $_v->[0]->[$_v->[1] + $_i] }}";
      if (this.IsStringBytes(load.Array.Type))
        return $"do {{ my ($_b, $_i) = ({arr}, {idx}); die \"IndexOutOfRange: index $_i\\n\" if $_i >= length($$_b) || $_i < 0; vec($$_b, $_i, 8) }}";
      if (!load.Type.IsStruct && IsPlain(arr) && IsPlain(idx))
        return CheckedElement(arr, idx, "IndexOutOfRange");
      return $"do {{ my ($_a, $_i) = ({arr}, {idx}); die \"IndexOutOfRange: index $_i\\n\" if $_i >= @$_a || $_i < 0; {this.CopyInBlock(load.Type, "$_a->[$_i]")} }}";
    }

    /// <summary>
    /// Whether the Perl text of an operand reads a variable, a field of the receiver or a non-negative
    /// integer constant: an operand evaluated twice as cheaply as once and with no effect, which an
    /// element read checks and reads without a <c>do</c> block and its lexicals, half the cost in a loop.
    /// </summary>
    private static bool IsPlain(string text) => PlainOperand().IsMatch(text);

    [System.Text.RegularExpressions.GeneratedRegex(@"^(\$\$?\w+(->\{'?\w+'?\})?|\d+)$")]
    private static partial System.Text.RegularExpressions.Regex PlainOperand();

    /// <summary>
    /// The element of a plain array at a plain index, or the trap of the kind given where the index lies outside it. The number of
    /// elements is asked first: perl dies of it where the array is <c>undef</c>, while <c>$#{$a}</c> would make an empty one of it
    /// (#4339), and it is the faster of the two.
    /// </summary>
    private static string CheckedElement(string array, string index, string trap)
      => $"({index} < @{{{array}}} && {index} >= 0 ? {array}->[{index}] : die \"{trap}: index {index}\\n\")";

    private void EmitStoreStatement(IrStore store, StringBuilder text, int indent) {
      var pad = Indent(indent);
      var arr = this.EmitExpr(store.Array);
      var idx = this.EmitExpr(store.Index);
      var val = this.CopyIfStruct(store.Value.Type, this.EmitExpr(store.Value));
      if (store.Array.Type.IsView) {
        text.Append(pad).Append("do { my ($_v, $_i, $_x) = (").Append(arr).Append(", ").Append(idx).Append(", ").Append(val)
          .Append("); die \"IndexOutOfRange: index $_i\\n\" if $_i < 0 || $_i >= $_v->[2]; $_v->[0]->[$_v->[1] + $_i] = $_x; };\n");
        return;
      }
      if (this.IsStringBytes(store.Array.Type)) {
        text.Append(pad).Append("do { my ($_b, $_i, $_x) = (").Append(arr).Append(", ").Append(idx).Append(", ").Append(val)
          .Append("); die \"IndexOutOfRange: index $_i\\n\" if $_i >= length($$_b) || $_i < 0; vec($$_b, $_i, 8) = $_x; };\n");
        return;
      }
      text.Append(pad).Append("do { my ($_a, $_i, $_x) = (").Append(arr).Append(", ").Append(idx).Append(", ").Append(val)
        .Append("); die \"IndexOutOfRange: index $_i\\n\" if $_i >= @$_a || $_i < 0; $_a->[$_i] = $_x; };\n");
    }

    private string EmitIntrinsic(IrIntrinsic intrinsic) {
      var args = intrinsic.Arguments.Select(this.EmitExpr).ToArray();
      switch (intrinsic.Op) {
        case IrIntrinsicOp.ArrayOf:
          if (this.IsStringBytes(intrinsic.Type))
            return $"do {{ my $_b = pack('C*', {string.Join(", ", args)}); \\$_b }}";
          return $"[{string.Join(", ", args)}]";

        case IrIntrinsicOp.ArrayCopy:
          if (this.IsStringBytes(intrinsic.Arguments[0].Type))
            return $"do {{ my ($_s, $_si, $_d, $_di, $_n) = ({args[0]}, {args[1]}, {args[2]}, {args[3]}, {args[4]}); die \"IndexOutOfRange: invalid copy range\\n\" if $_n < 0 || $_si < 0 || $_di < 0 || $_si + $_n > length($$_s) || $_di + $_n > length($$_d); substr($$_d, $_di, $_n, substr($$_s, $_si, $_n)) if $_n > 0; }}";
          return $"{this.HelperCall(PerlHelpers.ArrayCopy)}({string.Join(", ", args)})";

        case IrIntrinsicOp.ArrayFill:
          if (this.IsStringBytes(intrinsic.Arguments[0].Type))
            return $"do {{ my ($_b, $_v) = ({args[0]}, {args[1]}); $$_b = chr($_v & 0xFF) x length($$_b); }}";
          return $"do {{ my ($_a, $_v) = ({args[0]}, {args[1]}); @$_a[0 .. $#$_a] = ($_v) x scalar(@$_a) if @$_a; }}";

        case IrIntrinsicOp.ArrayClear:
          if (this.IsStringBytes(intrinsic.Arguments[0].Type))
            return $"do {{ my $_b = {args[0]}; $$_b = \"\\0\" x length($$_b); }}";
          return $"do {{ my $_a = {args[0]}; @$_a[0 .. $#$_a] = ({this.DefaultValue(intrinsic.Arguments[0].Type.Element!)}) x scalar(@$_a) if @$_a; }}";

        case IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig:
          return this.EmitEndianLoad(intrinsic.Op == IrIntrinsicOp.LoadLittle, intrinsic.Type, intrinsic.Arguments[0].Type, args[0], args[1]);

        case IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig:
          return this.EmitEndianStore(intrinsic.Op == IrIntrinsicOp.StoreLittle, intrinsic.Arguments[2].Type, intrinsic.Arguments[0].Type, args[0], args[1], args[2]);

        // A memory or a view is the buffer, the offset and the length already (#2848, #3037, #3111).
        case IrIntrinsicOp.ViewOf when intrinsic.Arguments[0].Type is { IsMemory: true } or { IsView: true }:
          return intrinsic.Arguments.Count == 1 ? args[0]
            : $"{this.HelperCall(PerlHelpers.ViewSlice)}({args[0]}, {args[1]}, {(intrinsic.Arguments.Count == 2 ? "undef" : args[2])})";

        case IrIntrinsicOp.ViewOf:
          if (intrinsic.Arguments.Count == 1)
            return $"do {{ my $_s = {args[0]}; [$_s, 0, scalar(@$_s)] }}";
          if (intrinsic.Arguments.Count == 2)
            return $"do {{ my $_s = {args[0]}; {this.HelperCall(PerlHelpers.ViewSlice)}([$_s, 0, scalar(@$_s)], {args[1]}, undef) }}";
          return $"do {{ my $_s = {args[0]}; {this.HelperCall(PerlHelpers.ViewSlice)}([$_s, 0, scalar(@$_s)], {args[1]}, {args[2]}) }}";

        case IrIntrinsicOp.Slice:
          return intrinsic.Arguments.Count == 2
            ? $"{this.HelperCall(PerlHelpers.ViewSlice)}({args[0]}, {args[1]}, undef)"
            : $"{this.HelperCall(PerlHelpers.ViewSlice)}({args[0]}, {args[1]}, {args[2]})";

        case IrIntrinsicOp.ViewLength:
          return $"({args[0]})->[2]";

        case IrIntrinsicOp.StackAlloc:
          return $"do {{ my $_n = {args[0]}; die \"Overflow: negative stackalloc\\n\" if $_n < 0; [[({this.DefaultValue(intrinsic.Type.Element!)}) x $_n], 0, $_n] }}";

        case IrIntrinsicOp.ViewCopy:
          return $"{this.HelperCall(PerlHelpers.ViewCopy)}({args[0]}, {args[1]}, 0)";

        case IrIntrinsicOp.ViewTryCopy:
          return $"{this.HelperCall(PerlHelpers.ViewCopy)}({args[0]}, {args[1]}, 1)";

        case IrIntrinsicOp.ViewFill:
          return $"do {{ my ($_v, $_x) = ({args[0]}, {args[1]}); my ($_b, $_o, $_l) = @$_v; @$_b[$_o .. $_o + $_l - 1] = ($_x) x $_l if $_l > 0; }}";

        case IrIntrinsicOp.ViewEqual:
          return $"{this.HelperCall(PerlHelpers.ViewEqual)}({args[0]}, {args[1]})";

        case IrIntrinsicOp.ViewToArray:
          return $"do {{ my ($_b, $_o, $_l) = @{{{Deref(args[0])}}}; $_l > 0 ? [@$_b[$_o .. $_o + $_l - 1]] : [] }}";

        case IrIntrinsicOp.Reinterpret:
          this.Problems.Add(Diagnostic.Create(OverlayUnsupported, null,
            intrinsic.Arguments[0].Type.Element?.ToString() ?? intrinsic.Arguments[0].Type.ToString(),
            intrinsic.Type.Element?.ToString() ?? intrinsic.Type.ToString()) with {
            Cause = this._currentFunction is { } f ? $"function {f.Name}" : this._module.Name
          });
          return "0";

        case IrIntrinsicOp.Pin when intrinsic.Arguments[0].Type.IsView:
          return intrinsic.Arguments.Count == 1
            ? $"do {{ my $_s = {args[0]}; $_s->[2] > 0 ? [$_s->[0], $_s->[1]] : undef }}"
            : $"do {{ my ($_s, $_i) = ({args[0]}, {args[1]}); die \"IndexOutOfRange: index $_i\\n\" if $_i < 0 || $_i >= $_s->[2]; [$_s->[0], $_s->[1] + $_i] }}";

        case IrIntrinsicOp.Pin:
          if (intrinsic.Arguments.Count == 1)
            return $"do {{ my $_s = {args[0]}; defined($_s) && @$_s ? [$_s, 0] : undef }}";
          return $"do {{ my ($_s, $_i) = ({args[0]}, {args[1]}); die \"NullReference: null array\\n\" unless defined $_s; die \"IndexOutOfRange: index $_i\\n\" if $_i < 0 || $_i >= scalar(@$_s); [$_s, $_i] }}";

        case IrIntrinsicOp.AddressOf:
          return $"[[{this.LocalName(((IrLocalRef)intrinsic.Arguments[0]).Local)}], 0]";

        case IrIntrinsicOp.PointerAdd:
          return $"do {{ my ($_p, $_n) = ({args[0]}, {args[1]}); defined($_p) ? [$_p->[0], $_p->[1] + $_n] : undef }}";

        case IrIntrinsicOp.PointerDifference:
          return $"do {{ my ($_p, $_q) = ({args[0]}, {args[1]}); die \"InvalidOperation: pointers into different regions\\n\" unless defined($_p) && defined($_q) && $_p->[0] == $_q->[0]; $_p->[1] - $_q->[1] }}";

        case IrIntrinsicOp.PointerEqual:
          return $"do {{ my ($_p, $_q) = ({args[0]}, {args[1]}); (!defined($_p) && !defined($_q)) || (defined($_p) && defined($_q) && $_p->[0] == $_q->[0] && $_p->[1] == $_q->[1]) ? 1 : 0 }}";

        case IrIntrinsicOp.PointerNotEqual:
          return $"do {{ my ($_p, $_q) = ({args[0]}, {args[1]}); (!defined($_p) && !defined($_q)) || (defined($_p) && defined($_q) && $_p->[0] == $_q->[0] && $_p->[1] == $_q->[1]) ? 0 : 1 }}";

        case IrIntrinsicOp.PointerLess or IrIntrinsicOp.PointerLessOrEqual or IrIntrinsicOp.PointerGreater or IrIntrinsicOp.PointerGreaterOrEqual: {
          var cmp = intrinsic.Op switch {
            IrIntrinsicOp.PointerLess => "<",
            IrIntrinsicOp.PointerLessOrEqual => "<=",
            IrIntrinsicOp.PointerGreater => ">",
            _ => ">="
          };
          return $"do {{ my ($_p, $_q) = ({args[0]}, {args[1]}); die \"InvalidOperation: pointers into different regions\\n\" unless defined($_p) && defined($_q) && $_p->[0] == $_q->[0]; ($_p->[1] {cmp} $_q->[1]) ? 1 : 0 }}";
        }

        case IrIntrinsicOp.PointerLoad:
          return $"do {{ my $_p = {args[0]}; die \"NullReference: null pointer\\n\" unless defined $_p; my ($_b, $_o) = @$_p; die \"IndexOutOfRange: offset $_o\\n\" if $_o < 0 || $_o > $#$_b; $_b->[$_o] }}";

        case IrIntrinsicOp.PointerStore:
          return $"do {{ my ($_p, $_v) = ({args[0]}, {args[1]}); die \"NullReference: null pointer\\n\" unless defined $_p; my ($_b, $_o) = @$_p; die \"IndexOutOfRange: offset $_o\\n\" if $_o < 0 || $_o > $#$_b; $_b->[$_o] = $_v; }}";

        case IrIntrinsicOp.PointerCast:
          if (intrinsic.Arguments[0].Type.Element != intrinsic.Type.Element && intrinsic.Type.Element?.Representation != IrType.Void && intrinsic.Arguments[0].Type.Element?.Representation != IrType.Void) {
            this.Problems.Add(Diagnostic.Create(PointerUnsupported, null, $"{intrinsic.Arguments[0].Type} -> {intrinsic.Type}"));
            return "0";
          }
          return args[0];

        case >= IrIntrinsicOp.StrLength and <= IrIntrinsicOp.StrNextCodePoint:
          return this.EmitStringIntrinsic(intrinsic, args);

        case >= IrIntrinsicOp.EnumToString and <= IrIntrinsicOp.EnumValues:
          return this.EmitEnumIntrinsic(intrinsic, args);

        default:
          return this.EmitScalarIntrinsic(intrinsic);
      }
    }

    /// <summary>
    /// The statements that bind the array an endian access works on to <c>$_b</c>, the checked index of its first
    /// byte to <c>$_o</c> and a value to store to <c>$_v</c>. A view gives its buffer and is checked against its
    /// own length (#2948, #3074).
    /// </summary>
    private static string EndianBound(IrType bufferType, string buf, string offset, int width, string value) {
      var (name, given) = value.Length == 0 ? ("", "") : (", $_v", ", " + value);
      return bufferType.IsView
        ? $"my ($_s, $_o{name}) = ({buf}, {offset}{given}); die \"ArgumentOutOfRange: offset $_o\\n\" if $_o < 0 || $_o + {width} > $_s->[2]; my $_b = $_s->[0]; $_o += $_s->[1];"
        : $"my ($_b, $_o{name}) = ({buf}, {offset}{given}); die \"IndexOutOfRange: offset $_o\\n\" if $_o < 0 || $_o + {width} > scalar(@$_b);";
    }

    private string EmitEndianLoad(bool little, IrType valueType, IrType bufferType, string buf, string offset) {
      var width = valueType.Size;
      var unpackExpr = this.FormatUnpackExpr(valueType, little, "substr($$_b, $_o, " + width + ")");
      if (this.IsStringBytes(bufferType))
        return $"do {{ my ($_b, $_o) = ({buf}, {offset}); die \"IndexOutOfRange: offset $_o\\n\" if $_o < 0 || $_o + {width} > length($$_b); {unpackExpr} }}";

      var bound = EndianBound(bufferType, buf, offset, width, "");
      if (valueType is { IsInteger: true, IsLong: false }) {
        // Explicit shift-or for 16/32-bit integers in array storage (#432).
        var terms = Enumerable.Range(0, width).Select(k => {
          var byteIdx = little ? k : (width - 1 - k);
          var idxExpr = byteIdx == 0 ? "$_o" : $"$_o + {byteIdx}";
          return k == 0 ? $"$_b->[{idxExpr}]" : $"($_b->[{idxExpr}] << {k * 8})";
        });
        var expr = string.Join(" | ", terms);
        if (valueType.IsSigned)
          expr = Wrap(valueType, expr);
        return $"do {{ {bound} {expr} }}";
      }

      var packedBytes = $"pack('C{width}', @{{$_b}}[$_o .. $_o + {width - 1}])";
      return $"do {{ {bound} {this.FormatUnpackExpr(valueType, little, packedBytes)} }}";
    }

    private string EmitEndianStore(bool little, IrType valueType, IrType bufferType, string buf, string offset, string value) {
      var width = valueType.Size;
      var packExpr = this.FormatPackExpr(valueType, little, "$_v");
      if (this.IsStringBytes(bufferType))
        return $"do {{ my ($_b, $_o, $_v) = ({buf}, {offset}, {value}); die \"IndexOutOfRange: offset $_o\\n\" if $_o < 0 || $_o + {width} > length($$_b); substr($$_b, $_o, {width}, {packExpr}); }}";

      return $"do {{ {EndianBound(bufferType, buf, offset, width, value)} @{{$_b}}[$_o .. $_o + {width - 1}] = unpack('C{width}', {packExpr}); }}";
    }

    private string FormatUnpackExpr(IrType type, bool little, string bytesExpr) {
      if (this._profile.HasEndianPackModifiers)
        return $"unpack('{PackLetter(type, little)}', {bytesExpr})";

      return type.Kind switch {
        IrTypeKind.U16 => $"unpack('{(little ? "v" : "n")}', {bytesExpr})",
        IrTypeKind.I16 => Wrap(IrType.I16, $"unpack('{(little ? "v" : "n")}', {bytesExpr})"),
        IrTypeKind.U32 => $"unpack('{(little ? "V" : "N")}', {bytesExpr})",
        IrTypeKind.I32 => Wrap(IrType.I32, $"unpack('{(little ? "V" : "N")}', {bytesExpr})"),
        _ => $"unpack('{NativePackLetter(type)}', {this.HelperCall(PerlHelpers.SwapEndian)}({bytesExpr}, {(little ? 1 : 0)}))"
      };
    }

    private string FormatPackExpr(IrType type, bool little, string valExpr) {
      if (this._profile.HasEndianPackModifiers)
        return $"pack('{PackLetter(type, little)}', {valExpr})";

      return type.Kind switch {
        IrTypeKind.U16 or IrTypeKind.I16 => $"pack('{(little ? "v" : "n")}', ({valExpr}) & 0xFFFF)",
        IrTypeKind.U32 or IrTypeKind.I32 => $"pack('{(little ? "V" : "N")}', ({valExpr}) & 0xFFFFFFFF)",
        _ => $"{this.HelperCall(PerlHelpers.SwapEndian)}(pack('{NativePackLetter(type)}', {valExpr}), {(little ? 1 : 0)})"
      };
    }

    private static string NativePackLetter(IrType type) => type.Kind switch {
      IrTypeKind.U64 => "Q",
      IrTypeKind.I64 => "q",
      IrTypeKind.F32 => "f",
      _ => "d"
    };

    private static string PackLetter(IrType type, bool little) => (type.Kind, little) switch {
      (IrTypeKind.U16, true) => "v",
      (IrTypeKind.U16, false) => "n",
      (IrTypeKind.I16, true) => "s<",
      (IrTypeKind.I16, false) => "s>",
      (IrTypeKind.U32, true) => "V",
      (IrTypeKind.U32, false) => "N",
      (IrTypeKind.I32, true) => "l<",
      (IrTypeKind.I32, false) => "l>",
      (IrTypeKind.U64, true) => "Q<",
      (IrTypeKind.U64, false) => "Q>",
      (IrTypeKind.I64, true) => "q<",
      (IrTypeKind.I64, false) => "q>",
      (IrTypeKind.F32, true) => "f<",
      (IrTypeKind.F32, false) => "f>",
      (IrTypeKind.F64, true) => "d<",
      _ => "d>"
    };

    private string EmitStringIntrinsic(IrIntrinsic intrinsic, string[] args) {
      if (intrinsic.Op == IrIntrinsicOp.StrEquals)
        return this.EmitStringEquals(intrinsic.Arguments[0], intrinsic.Arguments[1], args[0], args[1]);

      // Every other operation of a null string is a null reference (#4339).
      args = [.. intrinsic.Arguments.Select((argument, at) => argument.Type.IsString ? this.NotNull(argument, args[at], "string") : args[at])];
      switch (intrinsic.Op) {
        case IrIntrinsicOp.StrLength:
          return $"length({args[0]})";
        case IrIntrinsicOp.StrCodeUnitAt:
          return $"do {{ my ($_s, $_i) = ({args[0]}, {args[1]}); die \"IndexOutOfRange: index $_i\\n\" if $_i < 0 || $_i >= length($_s); ord(substr($_s, $_i, 1)) }}";
        case IrIntrinsicOp.StrConcat:
          return "(" + string.Join(" . ", args) + ")";
        case IrIntrinsicOp.StrFromCodeUnit:
          return $"chr({args[0]})";
        case IrIntrinsicOp.StrFromCodeUnits:
          return args.Length == 1
            ? $"join('', map {{ chr($_) }} @{{{Deref(args[0])}}})"
            : $"do {{ my ($_a, $_i, $_n) = ({args[0]}, {args[1]}, {args[2]}); die \"IndexOutOfRange: invalid range\\n\" if $_i < 0 || $_n < 0 || $_i + $_n > scalar(@$_a); $_n == 0 ? '' : join('', map {{ chr($_) }} @$_a[$_i .. $_i + $_n - 1]) }}";
        case IrIntrinsicOp.StrToCodeUnits:
          return $"[ map {{ ord($_) }} split(//, {args[0]}) ]";
        case IrIntrinsicOp.StrRepeat: {
          var part = intrinsic.Arguments[0].Type.Representation == IrType.String ? args[0] : $"chr({args[0]})";
          return $"do {{ my ($_s, $_n) = ({part}, {args[1]}); die \"Overflow: negative repeat\\n\" if $_n < 0; $_s x $_n }}";
        }
        case IrIntrinsicOp.StrSubstring:
          return args.Length == 2
            ? $"do {{ my ($_s, $_i) = ({args[0]}, {args[1]}); die \"IndexOutOfRange: index $_i\\n\" if $_i < 0 || $_i > length($_s); substr($_s, $_i) }}"
            : $"do {{ my ($_s, $_i, $_n) = ({args[0]}, {args[1]}, {args[2]}); die \"IndexOutOfRange: invalid range\\n\" if $_i < 0 || $_n < 0 || $_i + $_n > length($_s); substr($_s, $_i, $_n) }}";
        case IrIntrinsicOp.StrCompareOrdinal:
          return $"({args[0]} cmp {args[1]})";
        case IrIntrinsicOp.StrIndexOf: {
          var needle = intrinsic.Arguments[1].Type.Representation == IrType.String ? args[1] : $"chr({args[1]})";
          return args.Length == 2
            ? $"index({args[0]}, {needle})"
            : $"do {{ my ($_s, $_n, $_f) = ({args[0]}, {needle}, {args[2]}); die \"IndexOutOfRange: index $_f\\n\" if $_f < 0 || $_f > length($_s); index($_s, $_n, $_f) }}";
        }
        case IrIntrinsicOp.StrLastIndexOf: {
          var needle = intrinsic.Arguments[1].Type.Representation == IrType.String ? args[1] : $"chr({args[1]})";
          return args.Length == 2
            ? $"rindex({args[0]}, {needle})"
            : $"do {{ my ($_s, $_n, $_f) = ({args[0]}, {needle}, {args[2]}); die \"IndexOutOfRange: index $_f\\n\" if $_f < 0 || $_f > length($_s); rindex($_s, $_n, $_f) }}";
        }
        case IrIntrinsicOp.StrStartsWith: {
          var needle = intrinsic.Arguments[1].Type.Representation == IrType.String ? args[1] : $"chr({args[1]})";
          return $"do {{ my ($_s, $_n) = ({args[0]}, {needle}); (length($_s) >= length($_n) && substr($_s, 0, length($_n)) eq $_n) ? 1 : 0 }}";
        }
        case IrIntrinsicOp.StrEndsWith: {
          var needle = intrinsic.Arguments[1].Type.Representation == IrType.String ? args[1] : $"chr({args[1]})";
          return $"do {{ my ($_s, $_n) = ({args[0]}, {needle}); (length($_s) >= length($_n) && substr($_s, length($_s) - length($_n)) eq $_n) ? 1 : 0 }}";
        }
        case IrIntrinsicOp.StrContains: {
          var needle = intrinsic.Arguments[1].Type.Representation == IrType.String ? args[1] : $"chr({args[1]})";
          return $"(index({args[0]}, {needle}) >= 0 ? 1 : 0)";
        }
        case IrIntrinsicOp.StrReplaceAll: {
          var oldVal = intrinsic.Arguments[1].Type.Representation == IrType.String ? args[1] : $"chr({args[1]})";
          var newVal = intrinsic.Arguments[2].Type.Representation == IrType.String ? args[2] : $"chr({args[2]})";
          return $"do {{ my ($_s, $_o, $_n) = ({args[0]}, {oldVal}, {newVal}); die \"InvalidOperation: empty needle\\n\" if length($_o) == 0; $_s =~ s/\\Q$_o\\E/$_n/g; $_s }}";
        }
        case IrIntrinsicOp.StrReplaceFirst:
          return $"do {{ my ($_s, $_o, $_n) = ({args[0]}, {args[1]}, {args[2]}); $_s =~ s/\\Q$_o\\E/$_n/; $_s }}";
        case IrIntrinsicOp.StrSplit: {
          var sep = intrinsic.Arguments[1].Type.Representation == IrType.String ? args[1] : $"chr({args[1]})";
          return $"do {{ my ($_s, $_p, $_l) = ({args[0]}, {sep}, {args[2]}); [ length($_p) == 0 ? split(//, $_s, $_l < 0 ? -1 : $_l) : split(/\\Q$_p\\E/, $_s, $_l < 0 ? -1 : $_l) ] }}";
        }
        case IrIntrinsicOp.StrJoin:
          return $"join({args[0]}, @{{{Deref(args[1])}}})";
        case IrIntrinsicOp.StrTrim:
          return $"{this.HelperCall(PerlHelpers.StrTrim)}({args[0]}, 0)";
        case IrIntrinsicOp.StrTrimStart:
          return $"{this.HelperCall(PerlHelpers.StrTrim)}({args[0]}, 1)";
        case IrIntrinsicOp.StrTrimEnd:
          return $"{this.HelperCall(PerlHelpers.StrTrim)}({args[0]}, 2)";
        case IrIntrinsicOp.StrPadStart:
          return $"{this.HelperCall(PerlHelpers.StrPad)}({args[0]}, {args[1]}, {args[2]}, 1)";
        case IrIntrinsicOp.StrPadEnd:
          return $"{this.HelperCall(PerlHelpers.StrPad)}({args[0]}, {args[1]}, {args[2]}, 0)";
        default:
          return this.UnsupportedOp(intrinsic.Op.ToString());
      }
    }

  }

}
