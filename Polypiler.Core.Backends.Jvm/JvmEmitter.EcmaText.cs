using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <content>
/// The text operations of JavaScript (#2894): the number text of ECMA-262, <c>parseInt</c> and the test of a
/// regular expression, each a static helper of the module's class written where it is called. The helpers call
/// nothing newer than the class library of Java 8.
/// </content>
public static partial class JvmEmitter {

  private const string StringClass = "java/lang/String";

  private const string FormatEcmaDescriptor = "(D)Ljava/lang/String;";

  private const string FixedEcmaDescriptor = "(DI)Ljava/lang/String;";

  private const string ParseIntEcmaDescriptor = "(Ljava/lang/String;I)D";

  private const string RegexTestDescriptor = "(Ljava/lang/String;Ljava/lang/String;Ljava/lang/String;)Z";

  /// <summary>The most bytes a <c>CONSTANT_Utf8_info</c> holds (JVMS §4.4.7).</summary>
  private const int MaximumConstantBytes = ConstantPool.MaximumTextBytes;

  /// <summary>
  /// The program of a regular expression as two string constants, which need no table made when the class loads:
  /// three characters per instruction - 0 a match, 1 the start, 2 the end, 3 one code unit of the ranges from the
  /// second character up to the third, 5 on to both of the two instructions - and two characters per range, the
  /// ranges of equal sets kept once. <see langword="null"/> for a program too long for a constant.
  /// </summary>
  private static (string Instructions, string Ranges)? RegexTables(IrIntrinsic intrinsic) {
    var (pattern, flags) = RegexOperations.Of(intrinsic);
    if (RegexOperations.ToProgram(pattern, flags) is not { } program)
      return null;

    var instructions = new StringBuilder();
    var ranges = new StringBuilder();
    var sets = new Dictionary<string, int>(StringComparer.Ordinal);
    for (var index = 0; index < program.Instructions.Count; ++index) {
      var (op, first, second) = program.Instructions[index];
      switch (op) {
        case 1 or 2:
          (first, second) = (index + 1, index + 1);
          break;
        case 3:
          var set = string.Concat(program.Ranges.Skip(first).Take(second - first).Select(range => $"{(char)range.Low}{(char)range.High}"));
          if (!sets.TryGetValue(set, out var start)) {
            sets[set] = start = ranges.Length;
            ranges.Append(set);
          }

          (first, second) = (start, start + set.Length);
          break;
        case 4:
          (op, second) = (5, first);
          break;
      }

      instructions.Append((char)op).Append((char)first).Append((char)second);
    }

    var tables = (Instructions: instructions.ToString(), Ranges: ranges.ToString());
    return ConstantPool.EncodeModifiedUtf8(tables.Ranges).Length <= MaximumConstantBytes ? tables : null;
  }

  /// <summary>A method body written with short names: a helper reads as the Java it stands for.</summary>
  private sealed class HelperBody(JvmCodeBuilder code) {

    public JvmCodeBuilder Code => code;

    public ushort Local(VType type) => code.AllocateLocal(type);

    public JvmLabel Label() => code.DefineLabel();

    public JvmLabel Here() {
      var label = code.DefineLabel();
      code.MarkLabel(label);
      return label;
    }

    public void Mark(JvmLabel label) => code.MarkLabel(label);

    public VType Object(string name) => VType.Object(code.Pool.AddClass(name));

    public void Ints(params ReadOnlySpan<ushort> slots) {
      foreach (var slot in slots)
        code.EmitLoad(slot, VType.Int);
    }

    public void SetInt(ushort slot) => code.EmitStore(slot, VType.Int);

    /// <summary><c>slot = value</c>.</summary>
    public void SetInt(ushort slot, int value) {
      code.EmitConstInt(value);
      this.SetInt(slot);
    }

    /// <summary>An operation of two <c>int</c>s, the second one a constant.</summary>
    public void With(JvmOpcode operation, int value) {
      code.EmitConstInt(value);
      code.EmitOp(operation, 2, VType.Int);
    }

    /// <summary><c>slot += value</c>.</summary>
    public void Step(ushort slot, int value) {
      this.Ints(slot);
      this.With(JvmOpcode.Iadd, value);
      this.SetInt(slot);
    }

    /// <summary>A jump that compares the <c>int</c> on the stack with a constant.</summary>
    public void Jump(JvmOpcode comparison, int value, JvmLabel target) {
      code.EmitConstInt(value);
      code.EmitBranch(comparison, target);
    }

    public void Static(string owner, string name, string descriptor, int arguments, VType result)
      => code.EmitInvoke(JvmOpcode.Invokestatic, owner, name, descriptor, arguments, result);

    public void Virtual(string owner, string name, string descriptor, int arguments, VType result)
      => code.EmitInvoke(JvmOpcode.Invokevirtual, owner, name, descriptor, arguments, result);

    /// <summary><c>text.length()</c>.</summary>
    public void Length(ushort text) {
      code.EmitLoad(text, this.Object(StringClass));
      this.Virtual(StringClass, "length", "()I", 0, VType.Int);
    }

    /// <summary><c>text.charAt(at + offset)</c>.</summary>
    public void CharAt(ushort text, ushort at, int offset = 0) {
      code.EmitLoad(text, this.Object(StringClass));
      this.Ints(at);
      if (offset != 0)
        this.With(JvmOpcode.Iadd, offset);

      this.Virtual(StringClass, "charAt", "(I)C", 1, VType.Int);
    }

  }

  private sealed partial class ModuleEmitter {

    /// <summary>
    /// <c>Number::toString(x, 10)</c> of ECMA-262 (§6.1.6.1.20). An integer up to 2^53 is the text of a
    /// <c>long</c>. Any other number is its exact value rounded to the fewest digits that read back:
    /// <c>Double.toString</c> finds these only from Java 19 on, and writes two digits where one is enough. The
    /// nearest decimal is tried before the next one away from zero, since below a power of two the doubles lie
    /// closer and the nearest may miss. A normal number starts at 15 digits, which every shorter text is found
    /// at with zeros behind it.
    /// </summary>
    private string EnsureFormatEcmaHelper() {
      const string name = "$formatEcma";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      const string Decimal = "java/math/BigDecimal";
      const string Context = "java/math/MathContext";
      const string Rounding = "java/math/RoundingMode";
      var code = new JvmCodeBuilder(this._pool, [VType.Double]);
      var body = new HelperBody(code);
      var (text, number, mode) = (body.Object(StringClass), body.Object(Decimal), body.Object(Rounding));
      var (magnitude, exact, rounded, digits) = (body.Local(VType.Double), body.Local(number), body.Local(number), body.Local(VType.Int));
      var (fraction, finite, next, found, exponential) = (body.Label(), body.Label(), body.Label(), body.Label(), body.Label());

      void Double(ushort slot) => code.EmitLoad(slot, VType.Double);
      void Compare(JvmOpcode comparison, double value, JvmOpcode jump, JvmLabel target) {
        code.EmitConstDoubleBits(BitConverter.DoubleToInt64Bits(value));
        code.EmitOp(comparison, 2, VType.Int);
        code.EmitBranch(jump, target);
      }

      Double(0);
      body.Static("java/lang/Math", "abs", "(D)D", 1, VType.Double);
      code.EmitStore(magnitude, VType.Double);

      // An integer; a NaN is none, and compares as greater here.
      Double(magnitude);
      Compare(JvmOpcode.Dcmpg, 9007199254740992, JvmOpcode.Ifgt, fraction);
      Double(0);
      code.EmitOp(JvmOpcode.D2l, 1, VType.Long);
      code.EmitOp(JvmOpcode.L2d, 1, VType.Double);
      Double(0);
      code.EmitOp(JvmOpcode.Dcmpl, 2, VType.Int);
      code.EmitBranch(JvmOpcode.Ifne, fraction);
      Double(0);
      code.EmitOp(JvmOpcode.D2l, 1, VType.Long);
      body.Static("java/lang/Long", "toString", "(J)Ljava/lang/String;", 1, text);
      code.EmitReturn(JvmOpcode.Areturn);

      // NaN, Infinity and -Infinity are spelled alike.
      body.Mark(fraction);
      Double(magnitude);
      Compare(JvmOpcode.Dcmpg, double.MaxValue, JvmOpcode.Ifle, finite);
      Double(0);
      body.Static("java/lang/Double", "toString", FormatEcmaDescriptor, 1, text);
      code.EmitReturn(JvmOpcode.Areturn);

      body.Mark(finite);
      code.EmitNew(Decimal);
      code.EmitDup();
      Double(0);
      code.EmitInvoke(JvmOpcode.Invokespecial, Decimal, "<init>", "(D)V", 1);
      code.EmitStore(exact, number);
      body.SetInt(digits, 15);
      var search = body.Label();
      Double(magnitude);
      Compare(JvmOpcode.Dcmpl, 2.2250738585072014E-308, JvmOpcode.Ifge, search);
      body.SetInt(digits, 1);

      body.Mark(search);
      foreach (var (rounding, missed) in new[] { ("HALF_EVEN", body.Label()), ("UP", next) }) {
        code.EmitLoad(exact, number);
        code.EmitNew(Context);
        code.EmitDup();
        body.Ints(digits);
        code.EmitStaticField(JvmOpcode.Getstatic, Rounding, rounding, $"L{Rounding};", mode);
        code.EmitInvoke(JvmOpcode.Invokespecial, Context, "<init>", $"(IL{Rounding};)V", 2);
        body.Virtual(Decimal, "round", $"(L{Context};)L{Decimal};", 1, number);
        code.EmitStore(rounded, number);
        code.EmitLoad(rounded, number);
        body.Virtual(Decimal, "doubleValue", "()D", 0, VType.Double);
        Double(0);
        code.EmitOp(JvmOpcode.Dcmpl, 2, VType.Int);
        code.EmitBranch(JvmOpcode.Ifne, missed);
        code.EmitGoto(found);
        body.Mark(missed);
      }

      body.Step(digits, 1);
      code.EmitGoto(search);

      body.Mark(found);
      code.EmitLoad(rounded, number);
      body.Virtual(Decimal, "stripTrailingZeros", $"()L{Decimal};", 0, number);
      code.EmitStore(rounded, number);
      Double(magnitude);
      Compare(JvmOpcode.Dcmpl, 1e21, JvmOpcode.Ifge, exponential);
      Double(magnitude);
      Compare(JvmOpcode.Dcmpl, 1e-6, JvmOpcode.Iflt, exponential);
      code.EmitLoad(rounded, number);
      body.Virtual(Decimal, "toPlainString", "()Ljava/lang/String;", 0, text);
      code.EmitReturn(JvmOpcode.Areturn);

      // BigDecimal lays the exponent form out as ECMA-262 does, but for the capital E.
      body.Mark(exponential);
      code.EmitLoad(rounded, number);
      body.Virtual(Decimal, "toString", "()Ljava/lang/String;", 0, text);
      code.EmitConstInt('E');
      code.EmitConstInt('e');
      body.Virtual(StringClass, "replace", "(CC)Ljava/lang/String;", 2, text);
      code.EmitReturn(JvmOpcode.Areturn);

      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, FormatEcmaDescriptor, code.Build()));
      return name;
    }

    /// <summary>
    /// <c>toFixed</c> of ECMA-262 (§21.1.3.3): the exact value of the double with a tie to the larger magnitude, the
    /// sign of a negative number also where it rounds to zero, and the text of the number itself from 1e21 on.
    /// </summary>
    private string EnsureFixedEcmaHelper() {
      const string name = "$fixedEcma";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      const string Decimal = "java/math/BigDecimal";
      const string Rounding = "java/math/RoundingMode";
      const ushort Digits = 2;
      var formatEcma = this.EnsureFormatEcmaHelper();
      var code = new JvmCodeBuilder(this._pool, [VType.Double, VType.Int]);
      var body = new HelperBody(code);
      var (text, number, mode) = (body.Object(StringClass), body.Object(Decimal), body.Object(Rounding));
      var (magnitude, written) = (body.Local(VType.Double), body.Local(text));
      var (finite, positive) = (body.Label(), body.Label());

      code.EmitLoad(0, VType.Double);
      body.Static("java/lang/Math", "abs", "(D)D", 1, VType.Double);
      code.EmitStore(magnitude, VType.Double);
      code.EmitLoad(magnitude, VType.Double);
      code.EmitConstDoubleBits(BitConverter.DoubleToInt64Bits(1e21));
      code.EmitOp(JvmOpcode.Dcmpg, 2, VType.Int);
      code.EmitBranch(JvmOpcode.Iflt, finite);
      code.EmitLoad(0, VType.Double);
      body.Static(this._internalClassName, formatEcma, FormatEcmaDescriptor, 1, text);
      code.EmitReturn(JvmOpcode.Areturn);

      body.Mark(finite);
      code.EmitNew(Decimal);
      code.EmitDup();
      code.EmitLoad(magnitude, VType.Double);
      code.EmitInvoke(JvmOpcode.Invokespecial, Decimal, "<init>", "(D)V", 1);
      body.Ints(Digits);
      code.EmitStaticField(JvmOpcode.Getstatic, Rounding, "HALF_UP", $"L{Rounding};", mode);
      body.Virtual(Decimal, "setScale", $"(IL{Rounding};)L{Decimal};", 2, number);
      body.Virtual(Decimal, "toPlainString", "()Ljava/lang/String;", 0, text);
      code.EmitStore(written, text);
      code.EmitLoad(0, VType.Double);
      code.EmitConstDoubleBits(0);
      code.EmitOp(JvmOpcode.Dcmpg, 2, VType.Int);
      code.EmitBranch(JvmOpcode.Ifge, positive);
      code.EmitConstString("-");
      code.EmitLoad(written, text);
      body.Virtual(StringClass, "concat", "(Ljava/lang/String;)Ljava/lang/String;", 1, text);
      code.EmitReturn(JvmOpcode.Areturn);
      body.Mark(positive);
      code.EmitLoad(written, text);
      code.EmitReturn(JvmOpcode.Areturn);

      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, FixedEcmaDescriptor, code.Build()));
      return name;
    }

    /// <summary>
    /// <c>parseInt</c> of ECMA-262 (§19.2.5), the radix 0 for none. Up to ten digits fit a <c>double</c> exactly in
    /// every radix; more are the nearest number in the radices 2, 4, 8, 10, 16 and 32, and in the others V8's
    /// approximation, as <see cref="NumberTextOperations.ParseIntEcma"/> has it.
    /// </summary>
    private string EnsureParseIntEcmaHelper() {
      const string name = "$parseIntEcma";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      const string Big = "java/math/BigInteger";
      const long MaximumMultiplier = uint.MaxValue / 36;
      var trim = this.EnsureStrTrimHelper();
      var code = new JvmCodeBuilder(this._pool, [VType.Object(this._pool.AddClass(StringClass)), VType.Int]);
      var body = new HelperBody(code);
      var text = body.Object(StringClass);
      const ushort Text = 0;
      const ushort Radix = 1;
      var (length, at, first, negative, unit) = (body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int));
      var (result, part, multiplier) = (body.Local(VType.Double), body.Local(VType.Long), body.Local(VType.Long));
      var (signed, unsigned, given, prefix, digits, none, some) = (body.Label(), body.Label(), body.Label(), body.Label(), body.Label(), body.Label(), body.Label());
      var (many, approximate, done, positive) = (body.Label(), body.Label(), body.Label(), body.Label());

      code.EmitLoad(Text, text);
      code.EmitConstInt(1);
      code.EmitConstInt(1);
      code.EmitConstInt(0);
      body.Static(this._internalClassName, trim, "(Ljava/lang/String;ZZZ)Ljava/lang/String;", 4, text);
      code.EmitStore(Text, text);
      body.Length(Text);
      body.SetInt(length);

      // A sign.
      body.Ints(length);
      code.EmitBranch(JvmOpcode.Ifeq, none);
      body.CharAt(Text, at);
      body.SetInt(unit);
      body.Ints(unit);
      body.Jump(JvmOpcode.IfIcmpeq, '+', signed);
      body.Ints(unit);
      body.Jump(JvmOpcode.IfIcmpne, '-', unsigned);
      body.SetInt(negative, 1);
      body.Mark(signed);
      body.SetInt(at, 1);
      body.Mark(unsigned);

      // The radix: none is 10, or 16 behind 0x, which the radix 16 drops too.
      body.Ints(Radix);
      code.EmitBranch(JvmOpcode.Ifne, given);
      body.SetInt(Radix, 10);
      code.EmitGoto(prefix);
      body.Mark(given);
      body.Ints(Radix);
      body.Jump(JvmOpcode.IfIcmplt, 2, none);
      body.Ints(Radix);
      body.Jump(JvmOpcode.IfIcmpgt, 36, none);
      body.Ints(Radix);
      body.Jump(JvmOpcode.IfIcmpne, 16, digits);
      body.Mark(prefix);
      body.Ints(length, at);
      code.EmitOp(JvmOpcode.Isub, 2, VType.Int);
      body.Jump(JvmOpcode.IfIcmplt, 2, digits);
      body.CharAt(Text, at);
      body.Jump(JvmOpcode.IfIcmpne, '0', digits);
      body.CharAt(Text, at, 1);
      body.With(JvmOpcode.Ior, 0x20);
      body.Jump(JvmOpcode.IfIcmpne, 'x', digits);
      body.Step(at, 2);
      body.SetInt(Radix, 16);

      // The digits, ASCII only: Character.digit takes those of every script.
      body.Mark(digits);
      body.Ints(at);
      body.SetInt(first);
      var end = body.Label();
      var scan = body.Here();
      body.Ints(at, length);
      code.EmitBranch(JvmOpcode.IfIcmpge, end);
      body.CharAt(Text, at);
      body.SetInt(unit);
      body.Ints(unit);
      body.Jump(JvmOpcode.IfIcmpge, 0x80, end);
      body.Ints(unit, Radix);
      body.Static("java/lang/Character", "digit", "(CI)I", 2, VType.Int);
      code.EmitBranch(JvmOpcode.Iflt, end);
      body.Step(at, 1);
      code.EmitGoto(scan);
      body.Mark(end);
      body.Ints(at, first);
      code.EmitBranch(JvmOpcode.IfIcmpne, some);
      body.Mark(none);
      code.EmitConstDoubleBits(BitConverter.DoubleToInt64Bits(double.NaN));
      code.EmitReturn(JvmOpcode.Dreturn);

      body.Mark(some);
      code.EmitLoad(Text, text);
      body.Ints(first, at);
      body.Virtual(StringClass, "substring", "(II)Ljava/lang/String;", 2, text);
      code.EmitStore(Text, text);
      body.Length(Text);
      body.SetInt(length);
      body.Ints(length);
      body.Jump(JvmOpcode.IfIcmpgt, 10, many);
      code.EmitLoad(Text, text);
      body.Ints(Radix);
      body.Static("java/lang/Long", "parseLong", "(Ljava/lang/String;I)J", 2, VType.Long);
      code.EmitOp(JvmOpcode.L2d, 1, VType.Double);
      code.EmitStore(result, VType.Double);
      code.EmitGoto(done);

      body.Mark(many);
      var exact = body.Label();
      body.Ints(Radix);
      body.Jump(JvmOpcode.IfIcmpeq, 10, exact);
      body.Ints(Radix, Radix);
      body.With(JvmOpcode.Isub, 1);
      code.EmitOp(JvmOpcode.Iand, 2, VType.Int);
      code.EmitBranch(JvmOpcode.Ifne, approximate);
      body.Mark(exact);
      code.EmitNew(Big);
      code.EmitDup();
      code.EmitLoad(Text, text);
      body.Ints(Radix);
      code.EmitInvoke(JvmOpcode.Invokespecial, Big, "<init>", "(Ljava/lang/String;I)V", 2);
      body.Virtual(Big, "doubleValue", "()D", 0, VType.Double);
      code.EmitStore(result, VType.Double);
      code.EmitGoto(done);

      // Runs of digits whose multiplier stays within 32 bits, counted from the first digit that is not 0.
      body.Mark(approximate);
      body.SetInt(at, 0);
      var (zeros, runs, run, added) = (body.Label(), body.Label(), body.Label(), body.Label());
      body.Mark(zeros);
      body.Ints(at, length);
      code.EmitBranch(JvmOpcode.IfIcmpge, done);
      body.CharAt(Text, at);
      body.Jump(JvmOpcode.IfIcmpne, '0', runs);
      body.Step(at, 1);
      code.EmitGoto(zeros);
      body.Mark(runs);
      body.Ints(at, length);
      code.EmitBranch(JvmOpcode.IfIcmpge, done);
      code.EmitConstLong(0);
      code.EmitStore(part, VType.Long);
      code.EmitConstLong(1);
      code.EmitStore(multiplier, VType.Long);
      void Scaled(ushort slot) {
        code.EmitLoad(slot, VType.Long);
        body.Ints(Radix);
        code.EmitOp(JvmOpcode.I2l, 1, VType.Long);
        code.EmitOp(JvmOpcode.Lmul, 2, VType.Long);
      }

      body.Mark(run);
      body.Ints(at, length);
      code.EmitBranch(JvmOpcode.IfIcmpge, added);
      Scaled(multiplier);
      code.EmitConstLong(MaximumMultiplier);
      code.EmitOp(JvmOpcode.Lcmp, 2, VType.Int);
      code.EmitBranch(JvmOpcode.Ifgt, added);
      Scaled(part);
      body.CharAt(Text, at);
      body.Ints(Radix);
      body.Static("java/lang/Character", "digit", "(CI)I", 2, VType.Int);
      code.EmitOp(JvmOpcode.I2l, 1, VType.Long);
      code.EmitOp(JvmOpcode.Ladd, 2, VType.Long);
      code.EmitStore(part, VType.Long);
      Scaled(multiplier);
      code.EmitStore(multiplier, VType.Long);
      body.Step(at, 1);
      code.EmitGoto(run);
      body.Mark(added);
      code.EmitLoad(result, VType.Double);
      code.EmitLoad(multiplier, VType.Long);
      code.EmitOp(JvmOpcode.L2d, 1, VType.Double);
      code.EmitOp(JvmOpcode.Dmul, 2, VType.Double);
      code.EmitLoad(part, VType.Long);
      code.EmitOp(JvmOpcode.L2d, 1, VType.Double);
      code.EmitOp(JvmOpcode.Dadd, 2, VType.Double);
      code.EmitStore(result, VType.Double);
      code.EmitGoto(runs);

      body.Mark(done);
      body.Ints(negative);
      code.EmitBranch(JvmOpcode.Ifeq, positive);
      code.EmitLoad(result, VType.Double);
      code.EmitOp(JvmOpcode.Dneg, 1, VType.Double);
      code.EmitReturn(JvmOpcode.Dreturn);
      body.Mark(positive);
      code.EmitLoad(result, VType.Double);
      code.EmitReturn(JvmOpcode.Dreturn);

      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, ParseIntEcmaDescriptor, code.Build()));
      return name;
    }

    /// <summary>
    /// Whether the program of <see cref="RegexTables"/> matches anywhere in a text: all the states the text can
    /// be in are walked at once, one UTF-16 code unit after the other, so a pattern never backtracks.
    /// <c>java.util.regex</c> matches code points and takes a pair of surrogates for one character.
    /// </summary>
    private string EnsureRegexTestHelper() {
      const string name = "$regexTest";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      var text = VType.Object(this._pool.AddClass(StringClass));
      var array = VType.Object(this._pool.AddClass("[I"));
      var code = new JvmCodeBuilder(this._pool, [text, text, text]);
      var body = new HelperBody(code);
      const ushort Text = 0;
      const ushort Instructions = 1;
      const ushort Ranges = 2;
      var (length, count, at, depth, moved, head) = (body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int));
      var (state, entry, op, first, second, unit) = (body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int));
      // seen[state] is one more than the last position the state was reached at.
      var (states, next, seen, swapped) = (body.Local(array), body.Local(array), body.Local(array), body.Local(array));
      var (follow, unmatched, matched, moves, skip, stepped) = (body.Label(), body.Label(), body.Label(), body.Label(), body.Label(), body.Label());

      void Reached() {
        body.Ints(at);
        body.With(JvmOpcode.Iadd, 1);
      }

      // if (seen[target] != at + 1) { seen[target] = at + 1; states[depth++] = target; }
      void Add(Action target) {
        var known = body.Label();
        code.EmitLoad(seen, array);
        target();
        code.EmitOp(JvmOpcode.Iaload, 2, VType.Int);
        Reached();
        code.EmitBranch(JvmOpcode.IfIcmpeq, known);
        code.EmitLoad(seen, array);
        target();
        Reached();
        code.EmitOp(JvmOpcode.Iastore, 3);
        code.EmitLoad(states, array);
        body.Ints(depth);
        target();
        code.EmitOp(JvmOpcode.Iastore, 3);
        body.Step(depth, 1);
        body.Mark(known);
      }

      body.Length(Text);
      body.SetInt(length);
      body.Length(Instructions);
      body.With(JvmOpcode.Idiv, 3);
      body.SetInt(count);
      foreach (var slot in new[] { states, next, seen }) {
        body.Ints(count);
        code.EmitNewPrimitiveArray(JvmArrayType.Int, "[I");
        code.EmitStore(slot, array);
      }

      // Every position can start a match.
      var position = body.Here();
      Add(() => code.EmitConstInt(0));
      body.SetInt(moved, 0);
      body.SetInt(head, 0);
      var walk = body.Here();
      body.Ints(head, depth);
      code.EmitBranch(JvmOpcode.IfIcmpge, stepped);
      code.EmitLoad(states, array);
      body.Ints(head);
      code.EmitOp(JvmOpcode.Iaload, 2, VType.Int);
      body.SetInt(state);
      body.Ints(state);
      body.With(JvmOpcode.Imul, 3);
      body.SetInt(entry);
      body.CharAt(Instructions, entry);
      body.SetInt(op);
      body.CharAt(Instructions, entry, 1);
      body.SetInt(first);
      body.CharAt(Instructions, entry, 2);
      body.SetInt(second);
      var (starts, ends) = (body.Label(), body.Label());
      body.Ints(op);
      code.EmitTableSwitch(follow, 0, [matched, starts, ends, moves]);

      body.Mark(starts);
      body.Ints(at);
      code.EmitBranch(JvmOpcode.Ifne, skip);
      code.EmitGoto(follow);
      body.Mark(ends);
      body.Ints(at, length);
      code.EmitBranch(JvmOpcode.IfIcmpne, skip);
      body.Mark(follow);
      Add(() => body.Ints(first));
      Add(() => body.Ints(second));
      code.EmitGoto(skip);

      // One code unit of the ranges, which are sorted.
      body.Mark(moves);
      body.Ints(at, length);
      code.EmitBranch(JvmOpcode.IfIcmpge, skip);
      body.CharAt(Text, at);
      body.SetInt(unit);
      var range = body.Here();
      var within = body.Label();
      body.Ints(first, second);
      code.EmitBranch(JvmOpcode.IfIcmpge, skip);
      body.Ints(unit);
      body.CharAt(Ranges, first);
      code.EmitBranch(JvmOpcode.IfIcmplt, skip);
      body.Ints(unit);
      body.CharAt(Ranges, first, 1);
      code.EmitBranch(JvmOpcode.IfIcmple, within);
      body.Step(first, 2);
      code.EmitGoto(range);
      body.Mark(within);
      code.EmitLoad(next, array);
      body.Ints(moved, state);
      body.With(JvmOpcode.Iadd, 1);
      code.EmitOp(JvmOpcode.Iastore, 3);
      body.Step(moved, 1);
      body.Mark(skip);
      body.Step(head, 1);
      code.EmitGoto(walk);

      body.Mark(stepped);
      body.Ints(at, length);
      code.EmitBranch(JvmOpcode.IfIcmpge, unmatched);
      body.Step(at, 1);
      code.EmitLoad(states, array);
      code.EmitStore(swapped, array);
      code.EmitLoad(next, array);
      code.EmitStore(states, array);
      code.EmitLoad(swapped, array);
      code.EmitStore(next, array);
      body.Ints(moved);
      body.SetInt(depth);
      body.SetInt(head, 0);
      var mark = body.Here();
      body.Ints(head, depth);
      code.EmitBranch(JvmOpcode.IfIcmpge, position);
      code.EmitLoad(seen, array);
      code.EmitLoad(states, array);
      body.Ints(head);
      code.EmitOp(JvmOpcode.Iaload, 2, VType.Int);
      Reached();
      code.EmitOp(JvmOpcode.Iastore, 3);
      body.Step(head, 1);
      code.EmitGoto(mark);

      body.Mark(matched);
      code.EmitConstInt(1);
      code.EmitReturn(JvmOpcode.Ireturn);
      body.Mark(unmatched);
      code.EmitConstInt(0);
      code.EmitReturn(JvmOpcode.Ireturn);

      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, RegexTestDescriptor, code.Build()));
      return name;
    }

    private sealed partial class MethodContext {

      /// <summary><see cref="IrIntrinsicOp.ParseIntEcma"/>: the text, and the radix or 0 for none.</summary>
      private void EmitParseIntEcma(IrIntrinsic intrinsic) {
        this.EmitExpr(intrinsic.Arguments[0]);
        if (intrinsic.Arguments.Count > 1)
          this.EmitExpr(intrinsic.Arguments[1]);
        else
          this.Code.EmitConstInt(0);

        this.EmitHelperCall(this._owner.EnsureParseIntEcmaHelper(), ParseIntEcmaDescriptor, 2, VType.Double);
      }

      /// <summary><see cref="IrIntrinsicOp.RegexTest"/>: the subject and the program of the pattern, which <see cref="CheckExpr"/> found to fit.</summary>
      private void EmitRegexTest(IrIntrinsic intrinsic) {
        var (instructions, ranges) = RegexTables(intrinsic)!.Value;
        this.EmitExpr(intrinsic.Arguments[0]);
        this.Code.EmitConstString(instructions);
        this.Code.EmitConstString(ranges);
        this.EmitHelperCall(this._owner.EnsureRegexTestHelper(), RegexTestDescriptor, 3, VType.Int);
      }

      private void EmitHelperCall(string helper, string descriptor, int arguments, VType result)
        => this.Code.EmitInvoke(JvmOpcode.Invokestatic, this._owner._internalClassName, helper, descriptor, arguments, result);

    }

  }

}
