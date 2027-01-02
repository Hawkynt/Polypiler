using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// The length of a match eight bytes at a time (#4909). HotSpot does not vectorize a loop that leaves on data. A static method of
/// the module finds how many bytes more are equal, as long as whole words lie in both sides and below the limit; the loop behind
/// it is the one of the source, with its checks, and does what is left.
/// </summary>
public static partial class JvmEmitter {

  private sealed partial class ModuleEmitter {

    /// <summary>The objects the constructors and methods of the module are called on.</summary>
    private readonly HashSet<IrLocal> _receivers = new(ReferenceEqualityComparer.Instance);

    /// <summary>Names the handle of the words where a loop of the module measures a match; before Java 9 there is none, and the loops stay.</summary>
    private void NameMatchWords() {
      var members = this._module.Types.OfType<IrClassType>().SelectMany(type => type.Constructors.Select(constructor => constructor.Function).Concat(type.Methods.Where(method => !method.IsStatic).Select(method => method.Function)));
      this._receivers.UnionWith(members.Select(member => this._functions[member].Parameters[0]));
      if (this._profile.MajorVersion >= VarHandleMajorVersion && this._module.Functions.SelectMany(function => JvmReferences.Statements(function.Body)).Any(statement => this.MatchOf(statement) is not null))
        this._byteOrderFields[(WordOf(8), true)] = "$vh_le_" + WordOf(8);
    }

    private JvmMatchLoop? MatchOf(IrStmt statement) => statement switch {
      IrWhile loop => JvmMatchLoop.Of(loop.Condition, loop.Body, null, this._receivers.Contains),
      IrFor loop => JvmMatchLoop.Of(loop.Condition, loop.Body, loop.Step, this._receivers.Contains),
      _ => null
    };

    /// <summary>
    /// The method for two kinds of holders:
    /// <code>
    /// static int $matching_AA(byte[] a, int x, byte[] b, int y, int n, int max) {
    ///   x += n; y += n;
    ///   if ((n | x | y) &lt; 0 || n &gt;= max || max - n &lt; 8 || x &gt; a.length - 8 || y &gt; b.length - 8) return 0;
    ///   long differing = word(a, x) ^ word(b, y);
    ///   if (differing != 0) return ~(Long.numberOfTrailingZeros(differing) &gt;&gt;&gt; 3);
    ///   int last = Math.min(max - n, Math.min(a.length - x, b.length - y)) - 8, at = 8;
    ///   for (; at &lt;= last; at += 8) {
    ///     differing = word(a, x + at) ^ word(b, y + at);
    ///     if (differing != 0) return ~(at + (Long.numberOfTrailingZeros(differing) &gt;&gt;&gt; 3));
    ///   }
    ///   return at;
    /// }
    /// </code>
    /// It returns how many bytes more are equal, and the complement of that where the next one is known to differ. The first word
    /// stands alone: most candidates of a compressor differ in it, and HotSpot makes a loop that is seldom entered a second time dear.
    /// A sum that overflows is negative, since neither part of it is. In a scan <c>if (a[x] != b[y]) return ~0;</c> stands in front
    /// of the first word: it is taken nearly always there, and costs the others more than it gives.
    /// </summary>
    /// <param name="left">What holds the bytes on the left.</param>
    /// <param name="right">What holds those on the right.</param>
    /// <param name="isScan">Whether the first byte is compared alone.</param>
    /// <returns>The name and the descriptor of the method.</returns>
    private (string Name, string Descriptor) EnsureMatching(IrType left, IrType right, bool isScan) {
      var name = $"$matching_{LetterOf(left)}{LetterOf(right)}{(isScan ? "_scan" : "")}";
      var descriptor = $"({this._names.Descriptor(left)}I{this._names.Descriptor(right)}III)I";
      if (!this._helperNames.TryAdd(name, name))
        return (name, descriptor);

      const ushort count = 4, limit = 5;
      var sides = new (IrType Holder, ushort Slot, ushort Place)[] { (left, 0, 1), (right, 2, 3) };
      var code = new JvmCodeBuilder(this._pool, [this._names.VerificationType(left, this._pool), VType.Int, this._names.VerificationType(right, this._pool), VType.Int, VType.Int, VType.Int]);
      var (next, none, end) = (code.DefineLabel(), code.DefineLabel(), code.DefineLabel());
      foreach (var (_, _, place) in sides) {
        code.EmitLoad(place, VType.Int);
        code.EmitLoad(count, VType.Int);
        code.EmitOp(JvmOpcode.Iadd, 2, VType.Int);
        code.EmitStore(place, VType.Int);
      }

      code.EmitLoad(count, VType.Int);
      foreach (var (_, _, place) in sides) {
        code.EmitLoad(place, VType.Int);
        code.EmitOp(JvmOpcode.Ior, 2, VType.Int);
      }

      code.EmitBranch(JvmOpcode.Iflt, none);
      code.EmitLoad(count, VType.Int);
      code.EmitLoad(limit, VType.Int);
      code.EmitBranch(JvmOpcode.IfIcmpge, none);
      code.EmitLoad(limit, VType.Int);
      code.EmitLoad(count, VType.Int);
      code.EmitOp(JvmOpcode.Isub, 2, VType.Int);
      code.EmitConstInt(8);
      code.EmitBranch(JvmOpcode.IfIcmplt, none);
      foreach (var (holder, slot, place) in sides) {
        code.EmitLoad(place, VType.Int);
        this.EmitLengthOf(code, holder, slot);
        code.EmitConstInt(8);
        code.EmitOp(JvmOpcode.Isub, 2, VType.Int);
        code.EmitBranch(JvmOpcode.IfIcmpgt, none);
      }

      if (isScan) {
        var same = code.DefineLabel();
        foreach (var (holder, slot, place) in sides) {
          this.EmitBytesOf(code, holder, slot);
          this.EmitIndexOf(code, holder, slot, place);
          code.EmitOp(JvmOpcode.Baload, 2, VType.Int);
        }

        code.EmitBranch(JvmOpcode.IfIcmpeq, same);
        code.EmitConstInt(-1);
        code.EmitReturn(JvmOpcode.Ireturn);
        code.MarkLabel(same);
      }

      var differing = code.AllocateLocal(VType.Long);
      this.EmitDifference(code, sides, differing, null);
      var (last, at) = (code.AllocateLocal(VType.Int), code.AllocateLocal(VType.Int));
      code.EmitLoad(limit, VType.Int);
      code.EmitLoad(count, VType.Int);
      code.EmitOp(JvmOpcode.Isub, 2, VType.Int);
      foreach (var (holder, slot, place) in sides) {
        this.EmitLengthOf(code, holder, slot);
        code.EmitLoad(place, VType.Int);
        code.EmitOp(JvmOpcode.Isub, 2, VType.Int);
        code.EmitInvoke(JvmOpcode.Invokestatic, "java/lang/Math", "min", "(II)I", 2, VType.Int);
      }

      code.EmitConstInt(8);
      code.EmitOp(JvmOpcode.Isub, 2, VType.Int);
      code.EmitStore(last, VType.Int);
      code.EmitConstInt(8);
      code.EmitStore(at, VType.Int);
      code.MarkLabel(next);
      code.EmitLoad(at, VType.Int);
      code.EmitLoad(last, VType.Int);
      code.EmitBranch(JvmOpcode.IfIcmpgt, end);
      this.EmitDifference(code, sides, differing, at);
      code.EmitIncrement(at, 8);
      code.EmitGoto(next);
      code.MarkLabel(end);
      code.EmitLoad(at, VType.Int);
      code.EmitReturn(JvmOpcode.Ireturn);
      code.MarkLabel(none);
      code.EmitConstInt(0);
      code.EmitReturn(JvmOpcode.Ireturn);
      this._moduleHelpers.Add(new(ClassFileWriter.AccStatic, name, descriptor, code.Build()));
      return (name, descriptor);
    }

    /// <summary>Compares a word of both sides and returns from the method where they differ.</summary>
    /// <param name="code">The code of the method.</param>
    /// <param name="sides">The holders, the slots they are in, and the slots of the places the first words are at.</param>
    /// <param name="differing">The slot of the exclusive or of both words.</param>
    /// <param name="at">The slot of the distance from the first word; <see langword="null"/> for that word itself.</param>
    private void EmitDifference(JvmCodeBuilder code, (IrType Holder, ushort Slot, ushort Place)[] sides, ushort differing, ushort? at) {
      var equal = code.DefineLabel();
      foreach (var (holder, slot, place) in sides) {
        this.EmitWordHandle(code, IrType.I64, true);
        this.EmitBytesOf(code, holder, slot);
        this.EmitIndexOf(code, holder, slot, place);
        if (at is { } distance) {
          code.EmitLoad(distance, VType.Int);
          code.EmitOp(JvmOpcode.Iadd, 2, VType.Int);
        }

        EmitWordGet(code, IrType.I64);
      }

      code.EmitOp(JvmOpcode.Lxor, 2, VType.Long);
      code.EmitStore(differing, VType.Long);
      code.EmitLoad(differing, VType.Long);
      code.EmitConstLong(0);
      code.EmitOp(JvmOpcode.Lcmp, 2, VType.Int);
      code.EmitBranch(JvmOpcode.Ifeq, equal);
      code.EmitLoad(differing, VType.Long);
      code.EmitInvoke(JvmOpcode.Invokestatic, "java/lang/Long", "numberOfTrailingZeros", "(J)I", 1, VType.Int);
      code.EmitConstInt(3);
      code.EmitOp(JvmOpcode.Iushr, 2, VType.Int);
      if (at is { } before) {
        code.EmitLoad(before, VType.Int);
        code.EmitOp(JvmOpcode.Iadd, 2, VType.Int);
      }

      code.EmitConstInt(-1);
      code.EmitOp(JvmOpcode.Ixor, 2, VType.Int);
      code.EmitReturn(JvmOpcode.Ireturn);
      code.MarkLabel(equal);
    }

    /// <summary>A start of 64 bits as one of 32; what does not fit is so small that no count makes an index of it.</summary>
    private (string Name, string Descriptor) EnsureMatchStart() {
      const string name = "$matchStart", descriptor = "(J)I";
      if (!this._helperNames.TryAdd(name, name))
        return (name, descriptor);

      var code = new JvmCodeBuilder(this._pool, [VType.Long]);
      var outside = code.DefineLabel();
      code.EmitLoad(0, VType.Long);
      code.EmitLoad(0, VType.Long);
      code.EmitOp(JvmOpcode.L2i, 1, VType.Int);
      code.EmitOp(JvmOpcode.I2l, 1, VType.Long);
      code.EmitOp(JvmOpcode.Lcmp, 2, VType.Int);
      code.EmitBranch(JvmOpcode.Ifne, outside);
      code.EmitLoad(0, VType.Long);
      code.EmitOp(JvmOpcode.L2i, 1, VType.Int);
      code.EmitReturn(JvmOpcode.Ireturn);
      code.MarkLabel(outside);
      code.EmitConstInt(int.MinValue);
      code.EmitReturn(JvmOpcode.Ireturn);
      this._moduleHelpers.Add(new(ClassFileWriter.AccStatic, name, descriptor, code.Build()));
      return (name, descriptor);
    }

    private static char LetterOf(IrType holder) => holder.IsView ? 'V' : holder.IsList ? 'L' : 'A';

    /// <summary>Pushes how many bytes a holder has.</summary>
    private void EmitLengthOf(JvmCodeBuilder code, IrType holder, ushort slot) {
      this.EmitHolder(code, holder, slot);
      if (holder.IsView || holder.IsList)
        code.EmitField(JvmOpcode.Getfield, this.HolderClassOf(holder), holder.IsView ? "length" : "size", "I", VType.Int);
      else
        code.EmitOp(JvmOpcode.Arraylength, 1, VType.Int);
    }

    /// <summary>Pushes the index a place has in the array of a holder.</summary>
    private void EmitIndexOf(JvmCodeBuilder code, IrType holder, ushort slot, ushort place) {
      code.EmitLoad(place, VType.Int);
      if (!holder.IsView)
        return;

      this.EmitHolder(code, holder, slot);
      code.EmitField(JvmOpcode.Getfield, this.HolderClassOf(holder), "offset", "I", VType.Int);
      code.EmitOp(JvmOpcode.Iadd, 2, VType.Int);
    }

    private void EmitHolder(JvmCodeBuilder code, IrType holder, ushort slot) => code.EmitLoad(slot, this._names.VerificationType(holder, this._pool));

    /// <summary>Pushes the array that has the bytes of a holder.</summary>
    private void EmitBytesOf(JvmCodeBuilder code, IrType holder, ushort slot) {
      this.EmitHolder(code, holder, slot);
      if (holder.IsView || holder.IsList)
        code.EmitField(JvmOpcode.Getfield, this.HolderClassOf(holder), holder.IsView ? "array" : "items", "[B", VType.Object(this._pool.AddClass("[B")));
    }

    private string HolderClassOf(IrType holder) => holder.IsView ? this.EnsureSpanClass(holder.Element!) : this._names.NumberListName(holder)!;

    private sealed partial class MethodContext {

      /// <summary>The nearest loop around the statement that is written.</summary>
      private IrStmt? _around;

      /// <summary>Writes the body of a loop.</summary>
      private void EmitLoopBody(IrBlock body, IrStmt loop) {
        var outer = this._around;
        this._around = loop;
        this.EmitStmt(body);
        this._around = outer;
      }

      /// <summary>Moves the count of a loop that measures a match on, in front of the loop, and past the loop where it has found the end.</summary>
      private void EmitMatching(IrStmt statement, JvmLabel behind) {
        if (!this._owner.HasWordHandle(IrType.I64, true) || this._owner.MatchOf(statement) is not { } match || !this.IsSlot(match.Count))
          return;

        var (name, descriptor) = this._owner.EnsureMatching(match.Left.Bytes.Type, match.Right.Bytes.Type, match.IsScan(this._around));
        foreach (var (bytes, start) in new[] { match.Left, match.Right }) {
          this.EmitExpr(bytes);
          this.EmitExpr(start);
          if (!start.Type.IsLong)
            continue;

          var (narrow, signature) = this._owner.EnsureMatchStart();
          this.EmitHelperCall(narrow, signature, 1, VType.Int);
        }

        var (count, more, onward) = (this._slots[match.Count], this.Code.AllocateLocal(VType.Int), this.Code.DefineLabel());
        this.Code.EmitLoad(count, VType.Int);
        this.EmitExpr(match.Limit);
        this.EmitHelperCall(name, descriptor, 6, VType.Int);
        this.Code.EmitStore(more, VType.Int);
        this.Code.EmitLoad(more, VType.Int);
        this.Code.EmitBranch(JvmOpcode.Ifge, onward);
        // n += ~more
        this.Code.EmitLoad(count, VType.Int);
        this.Code.EmitLoad(more, VType.Int);
        this.Code.EmitConstInt(-1);
        this.Code.EmitOp(JvmOpcode.Ixor, 2, VType.Int);
        this.Code.EmitOp(JvmOpcode.Iadd, 2, VType.Int);
        this.Code.EmitStore(count, VType.Int);
        this.Code.EmitGoto(behind);
        this.Code.MarkLabel(onward);
        this.Code.EmitLoad(count, VType.Int);
        this.Code.EmitLoad(more, VType.Int);
        this.Code.EmitOp(JvmOpcode.Iadd, 2, VType.Int);
        this.Code.EmitStore(count, VType.Int);
      }

    }

  }

}
