using System;
using System.Diagnostics.CodeAnalysis;
using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <content>
/// Numbers read from text and written to it by the rules of <c>docs/reference/number-text.md</c> (#4600): .NET's text of a
/// floating-point number, its <c>Parse</c>, and ECMA-262's <c>Number(s)</c> and <c>parseFloat</c>. The class library computes,
/// but its grammar is another one - <c>Double.parseDouble</c> takes <c>0x1p-2</c>, <c>1d</c> and blanks -, so the form of the text
/// is tested first. The helpers call nothing newer than the class library of Java 8.
/// </content>
public static partial class JvmEmitter {

  private const string BigDecimalClass = "java/math/BigDecimal";

  private const string RoundingModeClass = "java/math/RoundingMode";

  private const string ParseRealDescriptor = "(Ljava/lang/String;)D";

  private const string ParseSingleDescriptor = "(Ljava/lang/String;)F";

  private const string ParseIntegerDescriptor = "(Ljava/lang/String;JJ)J";

  private const string LiteralEndDescriptor = "(Ljava/lang/String;IZ)I";

  private sealed partial class HelperBody {

    public void Text(ushort slot) => code.EmitLoad(slot, this.Object(StringClass));

    public void SetText(ushort slot) => code.EmitStore(slot, this.Object(StringClass));

    /// <summary><c>slot = Math.abs(number)</c>, a <c>float</c> as the double it is.</summary>
    public void Magnitude(ushort number, VType type, ushort slot) {
      this.Real(number, type);
      this.Static("java/lang/Math", "abs", "(D)D", 1, VType.Double);
      code.EmitStore(slot, VType.Double);
    }

    /// <summary>A number of a local as a double.</summary>
    public void Real(ushort slot, VType type) {
      code.EmitLoad(slot, type);
      if (type == VType.Float)
        code.EmitOp(JvmOpcode.F2d, 1, VType.Double);
    }

    /// <summary>A jump that compares a double of a local with a constant; a NaN takes none that asks for less or more.</summary>
    public void JumpReal(ushort slot, double value, JvmOpcode jump, JvmLabel target) {
      code.EmitLoad(slot, VType.Double);
      code.EmitConstDoubleBits(BitConverter.DoubleToInt64Bits(value));
      code.EmitOp(jump is JvmOpcode.Iflt or JvmOpcode.Ifle ? JvmOpcode.Dcmpg : JvmOpcode.Dcmpl, 2, VType.Int);
      code.EmitBranch(jump, target);
    }

    /// <summary>Returns the text of a <c>long</c> for a double that is one of a magnitude up to a limit, else goes on at a label.</summary>
    public void WholeText(ushort number, ushort magnitude, double limit, JvmLabel otherwise, VType? type = null) {
      var given = type ?? VType.Double;
      this.JumpReal(magnitude, limit, JvmOpcode.Ifgt, otherwise);
      this.Real(number, given);
      code.EmitOp(JvmOpcode.D2l, 1, VType.Long);
      code.EmitOp(JvmOpcode.L2d, 1, VType.Double);
      this.Real(number, given);
      code.EmitOp(JvmOpcode.Dcmpl, 2, VType.Int);
      code.EmitBranch(JvmOpcode.Ifne, otherwise);
      this.Real(number, given);
      code.EmitOp(JvmOpcode.D2l, 1, VType.Long);
      this.Static("java/lang/Long", "toString", "(J)Ljava/lang/String;", 1, this.Object(StringClass));
      code.EmitReturn(JvmOpcode.Areturn);
    }

    /// <summary>Returns <c>NaN</c>, <c>Infinity</c> or <c>-Infinity</c>, which .NET, ECMA-262 and Java spell alike, for a number that is none.</summary>
    public void NameOfNoNumber(ushort number, ushort magnitude, double largest, VType? type = null) {
      var finite = this.Label();
      this.JumpReal(magnitude, largest, JvmOpcode.Ifle, finite);
      this.Real(number, type ?? VType.Double);
      this.Static("java/lang/Double", "toString", FormatEcmaDescriptor, 1, this.Object(StringClass));
      code.EmitReturn(JvmOpcode.Areturn);
      this.Mark(finite);
    }

    /// <summary>A jump where the sign of a double, that of -0 too, is minus.</summary>
    public void JumpNegative(ushort number, VType type, JvmLabel target) {
      this.Real(number, type);
      this.Static("java/lang/Double", "doubleToRawLongBits", "(D)J", 1, VType.Long);
      code.EmitConstLong(0);
      code.EmitOp(JvmOpcode.Lcmp, 2, VType.Int);
      code.EmitBranch(JvmOpcode.Iflt, target);
    }

    /// <summary>A jump where the character of a local is no digit: <c>(char)(unit - '0') &gt;= 10</c>.</summary>
    public void JumpNoDigit(ushort unit, JvmLabel target) {
      this.Ints(unit);
      this.With(JvmOpcode.Isub, '0');
      code.EmitOp(JvmOpcode.I2c, 1, VType.Int);
      this.Jump(JvmOpcode.IfIcmpge, 10, target);
    }

    /// <summary>A jump where the character of a local is none of .NET's blanks around a number: a tab to a carriage return, or a space.</summary>
    public void JumpNoBlank(ushort unit, JvmLabel target) {
      var blank = this.Label();
      this.Ints(unit);
      this.Jump(JvmOpcode.IfIcmpeq, ' ', blank);
      this.Ints(unit);
      this.With(JvmOpcode.Isub, '\t');
      code.EmitOp(JvmOpcode.I2c, 1, VType.Int);
      this.Jump(JvmOpcode.IfIcmpgt, '\r' - '\t', target);
      this.Mark(blank);
    }

    /// <summary>A jump where the character of a local is a sign.</summary>
    public void JumpSign(ushort unit, JvmLabel target) {
      this.Ints(unit);
      this.Jump(JvmOpcode.IfIcmpeq, '+', target);
      this.Ints(unit);
      this.Jump(JvmOpcode.IfIcmpeq, '-', target);
    }

    /// <summary><c>unit = text.charAt(at)</c>, or on to a label where the text ends.</summary>
    public void Next(ushort text, ushort at, ushort end, ushort unit, JvmLabel ended) {
      this.Ints(at, end);
      code.EmitBranch(JvmOpcode.IfIcmpge, ended);
      this.CharAt(text, at);
      this.SetInt(unit);
    }

    /// <summary><c>text.substring(from, to)</c>.</summary>
    public void Part(ushort text, ushort from, ushort to) {
      this.Text(text);
      this.Ints(from, to);
      this.Virtual(StringClass, "substring", "(II)Ljava/lang/String;", 2, this.Object(StringClass));
    }

  }

  private sealed partial class ModuleEmitter {

    /// <summary>
    /// The shortest decimal that reads back as a finite double or float, the nearest of them, without zeros at its end: the exact value
    /// rounded to the fewest digits. <c>Double.toString</c> finds these only from Java 19 on, and writes two digits where one
    /// is enough. The nearest decimal is tried before the next one away from zero, since below a power of two the
    /// numbers lie closer and the nearest may miss. A normal number starts at the digits every shorter text is found at
    /// with zeros behind it.
    /// </summary>
    private string EnsureShortestHelper(VType type) {
      const string name = "$shortest";
      var single = type == VType.Float;
      if (!this._helperNames.TryAdd(single ? name + "F" : name, name))
        return name;

      const string Context = "java/math/MathContext";
      var code = new JvmCodeBuilder(this._pool, [type]);
      var body = new HelperBody(code);
      var (number, mode) = (body.Object(BigDecimalClass), body.Object(RoundingModeClass));
      var (magnitude, exact, rounded, digits) = (body.Local(VType.Double), body.Local(number), body.Local(number), body.Local(VType.Int));
      var (search, next, found) = (body.Label(), body.Label(), body.Label());
      body.Magnitude(0, type, magnitude);
      code.EmitNew(BigDecimalClass);
      code.EmitDup();
      body.Real(0, type);
      code.EmitInvoke(JvmOpcode.Invokespecial, BigDecimalClass, "<init>", "(D)V", 1);
      code.EmitStore(exact, number);
      body.SetInt(digits, single ? 6 : 15);
      body.JumpReal(magnitude, single ? 1.17549435E-38f : 2.2250738585072014E-308, JvmOpcode.Ifge, search);
      body.SetInt(digits, 1);

      body.Mark(search);
      foreach (var (rounding, missed) in new[] { ("HALF_EVEN", body.Label()), ("UP", next) }) {
        code.EmitLoad(exact, number);
        code.EmitNew(Context);
        code.EmitDup();
        body.Ints(digits);
        code.EmitStaticField(JvmOpcode.Getstatic, RoundingModeClass, rounding, $"L{RoundingModeClass};", mode);
        code.EmitInvoke(JvmOpcode.Invokespecial, Context, "<init>", $"(IL{RoundingModeClass};)V", 2);
        body.Virtual(BigDecimalClass, "round", $"(L{Context};)L{BigDecimalClass};", 1, number);
        code.EmitStore(rounded, number);
        code.EmitLoad(rounded, number);
        body.Virtual(BigDecimalClass, single ? "floatValue" : "doubleValue", single ? "()F" : "()D", 0, type);
        code.EmitLoad(0, type);
        code.EmitOp(single ? JvmOpcode.Fcmpl : JvmOpcode.Dcmpl, 2, VType.Int);
        code.EmitBranch(JvmOpcode.Ifne, missed);
        code.EmitGoto(found);
        body.Mark(missed);
      }

      body.Step(digits, 1);
      code.EmitGoto(search);
      body.Mark(found);
      code.EmitLoad(rounded, number);
      body.Virtual(BigDecimalClass, "stripTrailingZeros", $"()L{BigDecimalClass};", 0, number);
      code.EmitReturn(JvmOpcode.Areturn);
      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, ShortestDescriptor(type), code.Build()));
      return name;
    }

    private static string ShortestDescriptor(VType type) => $"({(type == VType.Float ? "F" : "D")})L{BigDecimalClass};";

    /// <summary>Replaces the finite number on the stack by its shortest decimal.</summary>
    private void EmitShortest(JvmCodeBuilder code, VType type)
      => code.EmitInvoke(JvmOpcode.Invokestatic, this._internalClassName, this.EnsureShortestHelper(type), ShortestDescriptor(type), 1, VType.Object(this._pool.AddClass(BigDecimalClass)));

    /// <summary>
    /// .NET's <c>ToString(CultureInfo.InvariantCulture)</c> of a double or a float from .NET Core 3.0 on: the shortest digits, fixed while
    /// the exponent of the first one is above -5 and below 17 or 9, else <c>d.dddE±nn</c>; -0 keeps its sign.
    /// </summary>
    private string EnsureFormatDotNetHelper(VType type) {
      const string name = "$formatDotNet";
      var single = type == VType.Float;
      if (!this._helperNames.TryAdd(single ? name + "F" : name, name))
        return name;

      var code = new JvmCodeBuilder(this._pool, [type]);
      var body = new HelperBody(code);
      var (text, number) = (body.Object(StringClass), body.Object(BigDecimalClass));
      var (magnitude, rounded) = (body.Local(VType.Double), body.Local(number));
      var (fraction, some, zero, exponential) = (body.Label(), body.Label(), body.Label(), body.Label());
      body.Magnitude(0, type, magnitude);
      body.JumpReal(magnitude, 0, JvmOpcode.Ifne, some);
      body.JumpNegative(0, type, zero);
      code.EmitConstString("0");
      code.EmitReturn(JvmOpcode.Areturn);
      body.Mark(zero);
      code.EmitConstString("-0");
      code.EmitReturn(JvmOpcode.Areturn);

      body.Mark(some);
      body.WholeText(0, magnitude, single ? 16777216 : 9007199254740992, fraction, type);
      body.Mark(fraction);
      body.NameOfNoNumber(0, magnitude, single ? float.MaxValue : double.MaxValue, type);
      code.EmitLoad(0, type);
      this.EmitShortest(code, type);
      code.EmitStore(rounded, number);
      body.JumpReal(magnitude, single ? 1e-4f : 1e-4, JvmOpcode.Iflt, exponential);
      body.JumpReal(magnitude, single ? 1e9 : 1e17, JvmOpcode.Ifge, exponential);
      code.EmitLoad(rounded, number);
      body.Virtual(BigDecimalClass, "toPlainString", "()Ljava/lang/String;", 0, text);
      code.EmitReturn(JvmOpcode.Areturn);

      body.Mark(exponential);
      code.EmitLoad(rounded, number);
      this.EmitScientific(code);
      code.EmitReturn(JvmOpcode.Areturn);

      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, FormatDotNetDescriptor(type), code.Build()));
      return name;
    }

    private static string FormatDotNetDescriptor(VType type) => type == VType.Float ? "(F)Ljava/lang/String;" : FormatEcmaDescriptor;

    private const string ScientificDescriptor = $"(L{BigDecimalClass};)Ljava/lang/String;";

    /// <summary>
    /// A decimal without zeros at its end as <c>d.dddE±nn</c>, as .NET and Visual Basic lay it out: the point only in front of more
    /// digits, a sign of the exponent in any case, and two digits of it at least.
    /// </summary>
    private string EnsureScientificHelper() {
      const string name = "$scientific";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      const string Integer = "java/math/BigInteger";
      const string Append = "append";
      var code = new JvmCodeBuilder(this._pool, [VType.Object(this._pool.AddClass(BigDecimalClass))]);
      var body = new HelperBody(code);
      var (text, number, builder) = (body.Object(StringClass), body.Object(BigDecimalClass), body.Object(TextBuilderClass));
      var (digits, exponent) = (body.Local(text), body.Local(VType.Int));
      code.EmitLoad(0, number);
      body.Virtual(BigDecimalClass, "unscaledValue", $"()L{Integer};", 0, body.Object(Integer));
      body.Virtual(Integer, "abs", $"()L{Integer};", 0, body.Object(Integer));
      body.Virtual(Integer, "toString", "()Ljava/lang/String;", 0, text);
      body.SetText(digits);
      body.Length(digits);
      body.With(JvmOpcode.Isub, 1);
      code.EmitLoad(0, number);
      body.Virtual(BigDecimalClass, "scale", "()I", 0, VType.Int);
      code.EmitOp(JvmOpcode.Isub, 2, VType.Int);
      body.SetInt(exponent);

      void Appended(string descriptor, int arguments) => body.Virtual(TextBuilderClass, Append, $"({descriptor})L{TextBuilderClass};", arguments, builder);
      void Constant(string part) {
        code.EmitConstString(part);
        Appended("Ljava/lang/String;", 1);
      }

      var (positive, one, up, signed, wide) = (body.Label(), body.Label(), body.Label(), body.Label(), body.Label());
      var built = body.Local(builder);
      code.EmitNew(TextBuilderClass);
      code.EmitDup();
      code.EmitInvoke(JvmOpcode.Invokespecial, TextBuilderClass, "<init>", "()V", 0);
      code.EmitStore(built, builder);
      code.EmitLoad(0, number);
      body.Virtual(BigDecimalClass, "signum", "()I", 0, VType.Int);
      code.EmitBranch(JvmOpcode.Ifge, positive);
      code.EmitLoad(built, builder);
      Constant("-");
      code.EmitPop();
      body.Mark(positive);
      code.EmitLoad(built, builder);
      body.Text(digits);
      code.EmitConstInt(0);
      body.Virtual(StringClass, "charAt", "(I)C", 1, VType.Int);
      Appended("C", 1);
      code.EmitPop();
      body.Length(digits);
      body.Jump(JvmOpcode.IfIcmpeq, 1, one);
      code.EmitLoad(built, builder);
      Constant(".");
      body.Text(digits);
      code.EmitConstInt(1);
      body.Length(digits);
      Appended("Ljava/lang/CharSequence;II", 3);
      code.EmitPop();

      // The exponent has two digits at least.
      body.Mark(one);
      body.Ints(exponent);
      code.EmitBranch(JvmOpcode.Ifge, up);
      code.EmitLoad(built, builder);
      Constant("E-");
      code.EmitPop();
      body.Ints(exponent);
      code.EmitOp(JvmOpcode.Ineg, 1, VType.Int);
      body.SetInt(exponent);
      code.EmitGoto(signed);
      body.Mark(up);
      code.EmitLoad(built, builder);
      Constant("E+");
      code.EmitPop();
      body.Mark(signed);
      body.Ints(exponent);
      body.Jump(JvmOpcode.IfIcmpge, 10, wide);
      code.EmitLoad(built, builder);
      Constant("0");
      code.EmitPop();
      body.Mark(wide);
      code.EmitLoad(built, builder);
      body.Ints(exponent);
      Appended("I", 1);
      body.Virtual(TextBuilderClass, "toString", "()Ljava/lang/String;", 0, text);
      code.EmitReturn(JvmOpcode.Areturn);

      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, ScientificDescriptor, code.Build()));
      return name;
    }

    /// <summary>Replaces the decimal on the stack by its text with an exponent.</summary>
    private void EmitScientific(JvmCodeBuilder code)
      => code.EmitInvoke(JvmOpcode.Invokestatic, this._internalClassName, this.EnsureScientificHelper(), ScientificDescriptor, 1, VType.Object(this._pool.AddClass(StringClass)));

    private const string FormatVisualBasicDescriptor = "(DIC)Ljava/lang/String;";

    /// <summary>
    /// Visual Basic's <c>CStr</c> of a number (#4881), as oleaut32 lays it out: the exact value with the digits of its type, a tie to the
    /// even one, without zeros at the end; with an exponent where that of the first digit reaches the digits or the fixed form needs
    /// more decimal places than these. The separator stands for the point, which the names of no number keep.
    /// </summary>
    private string EnsureFormatVisualBasicHelper() {
      const string name = "$formatVisualBasic";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      const string Context = "java/math/MathContext";
      const ushort Digits = 2;
      const ushort Separator = 3;
      var code = new JvmCodeBuilder(this._pool, [VType.Double, VType.Int, VType.Int]);
      var body = new HelperBody(code);
      var (text, number, mode) = (body.Object(StringClass), body.Object(BigDecimalClass), body.Object(RoundingModeClass));
      var (magnitude, rounded, scale, written) = (body.Local(VType.Double), body.Local(number), body.Local(VType.Int), body.Local(text));
      var (some, infinite, finite, scientific, done) = (body.Label(), body.Label(), body.Label(), body.Label(), body.Label());
      void Gives(string constant) {
        code.EmitConstString(constant);
        code.EmitReturn(JvmOpcode.Areturn);
      }

      body.Magnitude(0, VType.Double, magnitude);
      body.JumpReal(magnitude, 0, JvmOpcode.Ifne, some);
      Gives("0");
      body.Mark(some);
      body.JumpReal(magnitude, double.MaxValue, JvmOpcode.Ifle, finite);
      body.JumpReal(0, double.MaxValue, JvmOpcode.Ifgt, infinite);
      // What is neither finite nor above every number is below all of them, or no number.
      var below = body.Label();
      body.JumpReal(0, 0, JvmOpcode.Iflt, below);
      Gives("-1.#IND");
      body.Mark(below);
      Gives("-1.#INF");
      body.Mark(infinite);
      Gives("1.#INF");

      body.Mark(finite);
      code.EmitNew(BigDecimalClass);
      code.EmitDup();
      code.EmitLoad(0, VType.Double);
      code.EmitInvoke(JvmOpcode.Invokespecial, BigDecimalClass, "<init>", "(D)V", 1);
      code.EmitNew(Context);
      code.EmitDup();
      body.Ints(Digits);
      code.EmitStaticField(JvmOpcode.Getstatic, RoundingModeClass, "HALF_EVEN", $"L{RoundingModeClass};", mode);
      code.EmitInvoke(JvmOpcode.Invokespecial, Context, "<init>", $"(IL{RoundingModeClass};)V", 2);
      body.Virtual(BigDecimalClass, "round", $"(L{Context};)L{BigDecimalClass};", 1, number);
      body.Virtual(BigDecimalClass, "stripTrailingZeros", $"()L{BigDecimalClass};", 0, number);
      code.EmitStore(rounded, number);
      code.EmitLoad(rounded, number);
      body.Virtual(BigDecimalClass, "scale", "()I", 0, VType.Int);
      body.SetInt(scale);
      // precision() - scale - 1 is the exponent of the first digit.
      body.Ints(scale, Digits);
      code.EmitBranch(JvmOpcode.IfIcmpgt, scientific);
      code.EmitLoad(rounded, number);
      body.Virtual(BigDecimalClass, "precision", "()I", 0, VType.Int);
      body.Ints(scale);
      code.EmitOp(JvmOpcode.Isub, 2, VType.Int);
      body.Ints(Digits);
      code.EmitBranch(JvmOpcode.IfIcmpgt, scientific);
      code.EmitLoad(rounded, number);
      body.Virtual(BigDecimalClass, "toPlainString", "()Ljava/lang/String;", 0, text);
      body.SetText(written);
      code.EmitGoto(done);
      body.Mark(scientific);
      code.EmitLoad(rounded, number);
      this.EmitScientific(code);
      body.SetText(written);
      body.Mark(done);
      body.Text(written);
      code.EmitConstInt('.');
      body.Ints(Separator);
      body.Virtual(StringClass, "replace", "(CC)Ljava/lang/String;", 2, text);
      code.EmitReturn(JvmOpcode.Areturn);
      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, FormatVisualBasicDescriptor, code.Build()));
      return name;
    }

    /// <summary>
    /// .NET's <c>ToString("F&lt;n&gt;", CultureInfo.InvariantCulture)</c> from .NET Core 3.0 on: the exact value with a tie to the even
    /// digit, never an exponent, and the sign of every negative number, that of -0 too.
    /// </summary>
    private string EnsureFixedDotNetHelper() {
      const string name = "$fixedDotNet";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      const ushort Digits = 2;
      var code = new JvmCodeBuilder(this._pool, [VType.Double, VType.Int]);
      var body = new HelperBody(code);
      var (text, number) = (body.Object(StringClass), body.Object(BigDecimalClass));
      var (magnitude, written, negative) = (body.Local(VType.Double), body.Local(text), body.Label());
      body.Magnitude(0, VType.Double, magnitude);
      body.NameOfNoNumber(0, magnitude, double.MaxValue);
      code.EmitNew(BigDecimalClass);
      code.EmitDup();
      code.EmitLoad(magnitude, VType.Double);
      code.EmitInvoke(JvmOpcode.Invokespecial, BigDecimalClass, "<init>", "(D)V", 1);
      body.Ints(Digits);
      code.EmitStaticField(JvmOpcode.Getstatic, RoundingModeClass, "HALF_EVEN", $"L{RoundingModeClass};", body.Object(RoundingModeClass));
      body.Virtual(BigDecimalClass, "setScale", $"(IL{RoundingModeClass};)L{BigDecimalClass};", 2, number);
      body.Virtual(BigDecimalClass, "toPlainString", "()Ljava/lang/String;", 0, text);
      body.SetText(written);
      body.JumpNegative(0, VType.Double, negative);
      body.Text(written);
      code.EmitReturn(JvmOpcode.Areturn);
      body.Mark(negative);
      code.EmitConstString("-");
      body.Text(written);
      body.Virtual(StringClass, "concat", "(Ljava/lang/String;)Ljava/lang/String;", 1, text);
      code.EmitReturn(JvmOpcode.Areturn);
      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, FixedEcmaDescriptor, code.Build()));
      return name;
    }

    /// <summary>
    /// .NET's <c>Parse</c> of an integer type (<c>NumberStyles.Integer</c>): blanks, a sign, digits, blanks, then only NULs. Behind the text
    /// stand the largest magnitude of a positive number and that of a negative one, both read as unsigned. The magnitude
    /// is unsigned as well; whether it left 64 bits is kept until the whole form is known, since a malformed text is no
    /// overflow.
    /// </summary>
    private string EnsureParseIntegerHelper() {
      const string name = "$parseInteger";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      const ushort Most = 1;
      const ushort MostNegative = 3;
      const long LastTenth = unchecked((long)(ulong.MaxValue / 10));
      var code = new JvmCodeBuilder(this._pool, [VType.Object(this._pool.AddClass(StringClass)), VType.Long, VType.Long]);
      var body = new HelperBody(code);
      var (end, at, first, unit, large) = (body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int));
      var (value, tens, result) = (body.Local(VType.Long), body.Local(VType.Long), body.Local(VType.Long));
      var (blanks, begun, digits, digit, added, counted, tail, zeros, ended, malformed, overflow, positive) = (body.Label(), body.Label(), body.Label(), body.Label(), body.Label(), body.Label(), body.Label(), body.Label(), body.Label(), body.Label(), body.Label(), body.Label());

      // left >u right
      void JumpAbove(ushort left, Action right, JvmLabel target) {
        code.EmitLoad(left, VType.Long);
        right();
        body.Static("java/lang/Long", "compareUnsigned", "(JJ)I", 2, VType.Int);
        code.EmitBranch(JvmOpcode.Ifgt, target);
      }

      body.Length(0);
      body.SetInt(end);
      body.Mark(blanks);
      body.Next(0, at, end, unit, malformed);
      body.JumpNoBlank(unit, begun);
      body.Step(at, 1);
      code.EmitGoto(blanks);

      body.Mark(begun);
      var signed = body.Label();
      body.JumpSign(unit, signed);
      code.EmitGoto(digits);
      body.Mark(signed);
      body.Step(at, 1);
      body.Ints(unit);
      body.Jump(JvmOpcode.IfIcmpne, '-', digits);
      code.EmitLoad(MostNegative, VType.Long);
      code.EmitStore(Most, VType.Long);
      body.SetInt(large, 0);
      var negative = body.Local(VType.Int);
      body.SetInt(negative, 1);

      body.Mark(digits);
      body.Ints(at);
      body.SetInt(first);
      body.Mark(digit);
      body.Next(0, at, end, unit, counted);
      body.JumpNoDigit(unit, counted);
      JumpAbove(value, () => code.EmitConstLong(LastTenth), overflow);
      code.EmitLoad(value, VType.Long);
      code.EmitConstLong(10);
      code.EmitOp(JvmOpcode.Lmul, 2, VType.Long);
      code.EmitStore(tens, VType.Long);
      code.EmitLoad(tens, VType.Long);
      body.Ints(unit);
      body.With(JvmOpcode.Isub, '0');
      code.EmitOp(JvmOpcode.I2l, 1, VType.Long);
      code.EmitOp(JvmOpcode.Ladd, 2, VType.Long);
      code.EmitStore(value, VType.Long);
      JumpAbove(tens, () => code.EmitLoad(value, VType.Long), overflow);
      code.EmitGoto(added);

      // Out of 64 bits: only the form of the rest matters, so the magnitude stays where every digit leaves it.
      body.Mark(overflow);
      body.SetInt(large, 1);
      code.EmitConstLong(0);
      code.EmitStore(value, VType.Long);
      body.Mark(added);
      body.Step(at, 1);
      code.EmitGoto(digit);

      body.Mark(counted);
      body.Ints(at, first);
      code.EmitBranch(JvmOpcode.IfIcmpeq, malformed);
      body.Mark(tail);
      body.Next(0, at, end, unit, ended);
      body.JumpNoBlank(unit, zeros);
      body.Step(at, 1);
      code.EmitGoto(tail);
      body.Mark(zeros);
      body.Next(0, at, end, unit, ended);
      body.Ints(unit);
      code.EmitBranch(JvmOpcode.Ifne, malformed);
      body.Step(at, 1);
      code.EmitGoto(zeros);

      var outside = body.Label();
      body.Mark(ended);
      body.Ints(large);
      code.EmitBranch(JvmOpcode.Ifne, outside);
      JumpAbove(value, () => code.EmitLoad(Most, VType.Long), outside);
      body.Ints(negative);
      code.EmitBranch(JvmOpcode.Ifeq, positive);
      code.EmitLoad(value, VType.Long);
      code.EmitOp(JvmOpcode.Lneg, 1, VType.Long);
      code.EmitReturn(JvmOpcode.Lreturn);
      body.Mark(positive);
      code.EmitLoad(value, VType.Long);
      code.EmitReturn(JvmOpcode.Lreturn);

      body.Mark(outside);
      this.ThrowDefault(code, IrExceptionClass.OverflowException);
      body.Mark(malformed);
      this.ThrowDefault(code, IrExceptionClass.FormatException);
      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, ParseIntegerDescriptor, code.Build()));
      return name;
    }

    private void ThrowDefault(JvmCodeBuilder code, IrClassType type) => this.Throw(code, type, IrExceptionClass.DefaultMessage(type));

    /// <summary>
    /// Where the decimal literal that begins at a position of a text ends, the position itself without one: a sign, digits, a point,
    /// digits, an exponent. An exponent without a digit does not belong to it. With .NET's group separators, commas stand
    /// behind a digit in front of the point.
    /// </summary>
    private string EnsureLiteralEndHelper() {
      const string name = "$literalEnd";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      const ushort From = 1;
      const ushort Grouped = 2;
      var code = new JvmCodeBuilder(this._pool, [VType.Object(this._pool.AddClass(StringClass)), VType.Int, VType.Int]);
      var body = new HelperBody(code);
      var (end, at, mark, unit, digits) = (body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int));
      var (signed, whole, counted, comma, point, fraction, read, number, power, unsigned, exponent) = (body.Label(), body.Label(), body.Label(), body.Label(), body.Label(), body.Label(), body.Label(), body.Label(), body.Label(), body.Label(), body.Label());
      var (none, done) = (body.Label(), body.Label());

      body.Length(0);
      body.SetInt(end);
      body.Ints(From);
      body.SetInt(at);
      body.Next(0, at, end, unit, none);
      body.JumpSign(unit, signed);
      code.EmitGoto(whole);
      body.Mark(signed);
      body.Step(at, 1);

      body.Mark(whole);
      body.Next(0, at, end, unit, read);
      body.JumpNoDigit(unit, comma);
      body.Mark(counted);
      body.Step(digits, 1);
      body.Step(at, 1);
      code.EmitGoto(whole);
      body.Mark(comma);
      body.Ints(unit);
      body.Jump(JvmOpcode.IfIcmpne, ',', point);
      body.Ints(Grouped);
      code.EmitBranch(JvmOpcode.Ifeq, point);
      body.Ints(digits);
      code.EmitBranch(JvmOpcode.Ifne, counted);

      body.Mark(point);
      body.Ints(unit);
      body.Jump(JvmOpcode.IfIcmpne, '.', read);
      body.Step(at, 1);
      body.Mark(fraction);
      body.Next(0, at, end, unit, read);
      body.JumpNoDigit(unit, read);
      body.Step(digits, 1);
      body.Step(at, 1);
      code.EmitGoto(fraction);

      body.Mark(read);
      body.Ints(digits);
      code.EmitBranch(JvmOpcode.Ifne, number);
      body.Mark(none);
      body.Ints(From);
      code.EmitReturn(JvmOpcode.Ireturn);

      body.Mark(number);
      body.Next(0, at, end, unit, done);
      body.Ints(unit);
      body.With(JvmOpcode.Ior, 0x20);
      body.Jump(JvmOpcode.IfIcmpne, 'e', done);
      body.Ints(at);
      body.With(JvmOpcode.Iadd, 1);
      body.SetInt(mark);
      body.Next(0, mark, end, unit, done);
      body.JumpSign(unit, power);
      code.EmitGoto(unsigned);
      body.Mark(power);
      body.Step(mark, 1);
      body.Mark(unsigned);
      body.Mark(exponent);
      body.Next(0, mark, end, unit, done);
      body.JumpNoDigit(unit, done);
      body.Step(mark, 1);
      body.Ints(mark);
      body.SetInt(at);
      code.EmitGoto(exponent);

      body.Mark(done);
      body.Ints(at);
      code.EmitReturn(JvmOpcode.Ireturn);
      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, LiteralEndDescriptor, code.Build()));
      return name;
    }

    /// <summary>Calls <c>$literalEnd(text, from, grouped)</c> and keeps what it gives.</summary>
    private void EmitLiteralEnd(HelperBody body, ushort text, ushort from, bool grouped, ushort result) {
      body.Text(text);
      body.Ints(from);
      body.Code.EmitConstInt(grouped ? 1 : 0);
      body.Static(this._internalClassName, this.EnsureLiteralEndHelper(), LiteralEndDescriptor, 3, VType.Int);
      body.SetInt(result);
    }

    /// <summary>Calls <c>$strTrim(text, ecma, start, end)</c> and keeps what it gives.</summary>
    private void EmitTrimmed(HelperBody body, ushort text, bool ecma, bool atEnd, ushort result) {
      body.Text(text);
      body.Code.EmitConstInt(ecma ? 1 : 0);
      body.Code.EmitConstInt(1);
      body.Code.EmitConstInt(atEnd ? 1 : 0);
      body.Static(this._internalClassName, this.EnsureStrTrimHelper(), "(Ljava/lang/String;ZZZ)Ljava/lang/String;", 4, body.Object(StringClass));
      body.SetText(result);
    }

    /// <summary>
    /// .NET's <c>Parse</c> of a double or a float (<c>NumberStyles.Float | NumberStyles.AllowThousands</c>) from .NET Core 3.0 on: the blanks and NULs an
    /// integer takes around it, else a name in any case between any white space. Lower case decides that, since
    /// <c>equalsIgnoreCase</c> takes U+0130 and U+0131 for an I.
    /// </summary>
    private string EnsureParseRealHelper(bool single) {
      var name = single ? "$parseSingle" : "$parseReal";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      const string Locale = "java/util/Locale";
      var result = single ? VType.Float : VType.Double;
      var code = new JvmCodeBuilder(this._pool, [VType.Object(this._pool.AddClass(StringClass))]);
      var body = new HelperBody(code);
      var text = body.Object(StringClass);
      var (at, end, last, unit, read, name_) = (body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int), body.Local(text));
      var (zeros, blanks, start, begun, named) = (body.Label(), body.Label(), body.Label(), body.Label(), body.Label());

      // unit = text.charAt(end - 1)
      void Last() {
        body.Ints(end);
        code.EmitBranch(JvmOpcode.Ifeq, named);
        body.Ints(end);
        body.With(JvmOpcode.Isub, 1);
        body.SetInt(last);
        body.CharAt(0, last);
        body.SetInt(unit);
      }

      body.Length(0);
      body.SetInt(end);
      body.Mark(zeros);
      Last();
      body.Ints(unit);
      code.EmitBranch(JvmOpcode.Ifne, blanks);
      body.Step(end, -1);
      code.EmitGoto(zeros);
      body.Mark(blanks);
      Last();
      body.JumpNoBlank(unit, start);
      body.Step(end, -1);
      code.EmitGoto(blanks);

      // A character that is no blank stands in front of the end.
      body.Mark(start);
      body.CharAt(0, at);
      body.SetInt(unit);
      body.JumpNoBlank(unit, begun);
      body.Step(at, 1);
      code.EmitGoto(start);
      body.Mark(begun);
      this.EmitLiteralEnd(body, 0, at, true, read);
      body.Ints(read, end);
      code.EmitBranch(JvmOpcode.IfIcmpne, named);
      body.Part(0, at, end);
      code.EmitConstString(",");
      code.EmitConstString("");
      body.Virtual(StringClass, "replace", "(Ljava/lang/CharSequence;Ljava/lang/CharSequence;)Ljava/lang/String;", 2, text);
      if (single)
        body.Static("java/lang/Float", "parseFloat", ParseSingleDescriptor, 1, result);
      else
        body.Static("java/lang/Double", "parseDouble", ParseRealDescriptor, 1, result);

      code.EmitReturn(single ? JvmOpcode.Freturn : JvmOpcode.Dreturn);

      body.Mark(named);
      this.EmitTrimmed(body, 0, false, true, name_);
      body.Text(name_);
      code.EmitStaticField(JvmOpcode.Getstatic, Locale, "ROOT", $"L{Locale};", body.Object(Locale));
      body.Virtual(StringClass, "toLowerCase", $"(L{Locale};)Ljava/lang/String;", 1, text);
      body.SetText(name_);
      foreach (var (spelled, value) in new[] { ("infinity", double.PositiveInfinity), ("+infinity", double.PositiveInfinity), ("-infinity", double.NegativeInfinity), ("nan", double.NaN), ("+nan", double.NaN), ("-nan", double.NaN) }) {
        var other = body.Label();
        code.EmitConstString(spelled);
        body.Text(name_);
        body.Virtual(StringClass, "equals", "(Ljava/lang/Object;)Z", 1, VType.Int);
        code.EmitBranch(JvmOpcode.Ifeq, other);
        body.Constant(value, single);
        code.EmitReturn(single ? JvmOpcode.Freturn : JvmOpcode.Dreturn);
        body.Mark(other);
      }

      this.ThrowDefault(code, IrExceptionClass.FormatException);
      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, single ? ParseSingleDescriptor : ParseRealDescriptor, code.Build()));
      return name;
    }

    /// <summary>
    /// ECMA-262's <c>StringToNumber</c> (§7.1.4.1.1), which <c>Number(s)</c> and <c>+s</c> apply: nothing between white space is 0,
    /// <c>0x</c>, <c>0o</c> and <c>0b</c> take the digits of their radix without a sign, anything else than a whole literal
    /// or a name is a NaN.
    /// </summary>
    private string EnsureParseNumberEcmaHelper() {
      const string name = "$parseNumberEcma";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      const string Big = "java/math/BigInteger";
      var code = new JvmCodeBuilder(this._pool, [VType.Object(this._pool.AddClass(StringClass))]);
      var body = new HelperBody(code);
      var (at, end, read, unit, radix) = (body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int), body.Local(VType.Int));
      var (some, literal, prefixed, given, digits, value, none) = (body.Label(), body.Label(), body.Label(), body.Label(), body.Label(), body.Label(), body.Label());
      this.EmitTrimmed(body, 0, true, true, 0);
      body.Length(0);
      body.SetInt(end);
      body.Ints(end);
      code.EmitBranch(JvmOpcode.Ifne, some);
      code.EmitConstDoubleBits(0);
      code.EmitReturn(JvmOpcode.Dreturn);

      body.Mark(some);
      this.EmitLiteralEnd(body, 0, at, false, read);
      body.Ints(read, end);
      code.EmitBranch(JvmOpcode.IfIcmpeq, literal);
      foreach (var infinity in new[] { "Infinity", "+Infinity", "-Infinity" }) {
        code.EmitConstString(infinity);
        body.Text(0);
        body.Virtual(StringClass, "equals", "(Ljava/lang/Object;)Z", 1, VType.Int);
        code.EmitBranch(JvmOpcode.Ifne, literal);
      }

      code.EmitGoto(prefixed);
      body.Mark(literal);
      body.Text(0);
      body.Static("java/lang/Double", "parseDouble", ParseRealDescriptor, 1, VType.Double);
      code.EmitReturn(JvmOpcode.Dreturn);

      body.Mark(prefixed);
      body.Ints(end);
      body.Jump(JvmOpcode.IfIcmplt, 3, none);
      body.CharAt(0, at);
      body.Jump(JvmOpcode.IfIcmpne, '0', none);
      body.CharAt(0, at, 1);
      body.With(JvmOpcode.Ior, 0x20);
      body.SetInt(unit);
      foreach (var (letter, of) in new[] { ('x', 16), ('o', 8), ('b', 2) }) {
        body.SetInt(radix, of);
        body.Ints(unit);
        body.Jump(JvmOpcode.IfIcmpeq, letter, given);
      }

      body.Mark(none);
      code.EmitConstDoubleBits(BitConverter.DoubleToInt64Bits(double.NaN));
      code.EmitReturn(JvmOpcode.Dreturn);

      // ASCII only: Character.digit takes the digits of every script, and BigInteger a sign.
      body.Mark(given);
      body.SetInt(at, 2);
      body.Mark(digits);
      body.Next(0, at, end, unit, value);
      body.Ints(unit);
      body.Jump(JvmOpcode.IfIcmpge, 0x80, none);
      body.Ints(unit, radix);
      body.Static("java/lang/Character", "digit", "(CI)I", 2, VType.Int);
      code.EmitBranch(JvmOpcode.Iflt, none);
      body.Step(at, 1);
      code.EmitGoto(digits);
      body.Mark(value);
      code.EmitNew(Big);
      code.EmitDup();
      body.Text(0);
      code.EmitConstInt(2);
      body.Virtual(StringClass, "substring", "(I)Ljava/lang/String;", 1, body.Object(StringClass));
      body.Ints(radix);
      code.EmitInvoke(JvmOpcode.Invokespecial, Big, "<init>", "(Ljava/lang/String;I)V", 2);
      body.Virtual(Big, "doubleValue", "()D", 0, VType.Double);
      code.EmitReturn(JvmOpcode.Dreturn);
      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, ParseRealDescriptor, code.Build()));
      return name;
    }

    /// <summary>ECMA-262's <c>parseFloat</c> (§19.2.4): the longest prefix behind white space that is a decimal literal or an infinity, else a NaN.</summary>
    private string EnsureParseFloatEcmaHelper() {
      const string name = "$parseFloatEcma";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      var code = new JvmCodeBuilder(this._pool, [VType.Object(this._pool.AddClass(StringClass))]);
      var body = new HelperBody(code);
      var (at, read) = (body.Local(VType.Int), body.Local(VType.Int));
      var none = body.Label();
      this.EmitTrimmed(body, 0, true, false, 0);
      this.EmitLiteralEnd(body, 0, at, false, read);
      body.Ints(read);
      code.EmitBranch(JvmOpcode.Ifeq, none);
      body.Part(0, at, read);
      body.Static("java/lang/Double", "parseDouble", ParseRealDescriptor, 1, VType.Double);
      code.EmitReturn(JvmOpcode.Dreturn);

      body.Mark(none);
      foreach (var (spelled, value) in new[] { ("Infinity", double.PositiveInfinity), ("+Infinity", double.PositiveInfinity), ("-Infinity", double.NegativeInfinity) }) {
        var other = body.Label();
        body.Text(0);
        code.EmitConstString(spelled);
        body.Virtual(StringClass, "startsWith", "(Ljava/lang/String;)Z", 1, VType.Int);
        code.EmitBranch(JvmOpcode.Ifeq, other);
        body.Constant(value, false);
        code.EmitReturn(JvmOpcode.Dreturn);
        body.Mark(other);
      }

      body.Constant(double.NaN, false);
      code.EmitReturn(JvmOpcode.Dreturn);
      this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, ParseRealDescriptor, code.Build()));
      return name;
    }

    private sealed partial class MethodContext {

      /// <summary><see cref="IrIntrinsicOp.FormatDotNet"/> of a double or a float.</summary>
      private void EmitFormatDotNet(IrExpr value) {
        var type = value.Type.Representation == IrType.F32 ? VType.Float : VType.Double;
        this.EmitExpr(value);
        this.EmitHelperCall(this._owner.EnsureFormatDotNetHelper(type), FormatDotNetDescriptor(type), 1, VType.Object(this.Pool.AddClass(StringClass)));
      }

      /// <summary><see cref="IrIntrinsicOp.FormatVisualBasic"/> of a double with its 15 digits or a float with its 7.</summary>
      private void EmitFormatVisualBasic(IrExpr value, IrExpr separator) {
        this.EmitExpr(value);
        var single = value.Type.Representation == IrType.F32;
        if (single)
          this.Code.EmitOp(JvmOpcode.F2d, 1, VType.Double);
        this.Code.EmitConstInt(single ? 7 : 15);
        this.EmitExpr(separator);
        this.EmitHelperCall(this._owner.EnsureFormatVisualBasicHelper(), FormatVisualBasicDescriptor, 3, VType.Object(this.Pool.AddClass(StringClass)));
      }

      /// <summary><see cref="IrIntrinsicOp.ParseDotNet"/>: an integer with the largest magnitudes of its type, of an unsigned one 0 below zero.</summary>
      private void EmitParseDotNet(IrExpr text, IrType type) {
        this.EmitExpr(text);
        if (type.IsFloat) {
          var single = type.Representation == IrType.F32;
          this.EmitHelperCall(this._owner.EnsureParseRealHelper(single), single ? ParseSingleDescriptor : ParseRealDescriptor, 1, single ? VType.Float : VType.Double);
          return;
        }

        var integer = type.Integral;
        this.Code.EmitConstLong(unchecked((long)(ulong)IrOperators.Maximum(integer)));
        this.Code.EmitConstLong(unchecked((long)(ulong)-IrOperators.Minimum(integer)));
        this.EmitHelperCall(this._owner.EnsureParseIntegerHelper(), ParseIntegerDescriptor, 3, VType.Long);
        if (!integer.IsLong)
          this.Code.EmitOp(JvmOpcode.L2i, 1, VType.Int);
      }

    }

  }

}
