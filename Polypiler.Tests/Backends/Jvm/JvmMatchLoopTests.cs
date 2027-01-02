using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The length of a match (#4909): <c>while (n &lt; max &amp;&amp; a[x + n] == b[y + n]) ++n</c> gets a call in front that moves <c>n</c> on eight
/// bytes at a time. The values are those of the same loop in .NET; the exceptions are those of the loop without the call.
/// </summary>
[TestFixture]
public sealed class JvmMatchLoopTests {

  private const string Call = "$matching_";

  /// <summary>What holds the bytes.</summary>
  private enum Holder { Array, View, List }

  /// <summary>How the loop is written.</summary>
  private enum Form { While, WhileStep, For, Reversed, Plain }

  private static readonly (int A, int B)[] _sizes = [(0, 9), (7, 8), (8, 8), (9, 30), (30, 17), (40, 40)];

  private static readonly (int X, int Y)[] _starts = [(0, 0), (1, 0), (0, 3), (5, 5), (-1, 0), (0, -2), (int.MaxValue, 0), (0, int.MaxValue - 3), (int.MinValue, 1)];

  private static readonly (int First, int Limit)[] _counts = [
    (0, 0), (0, 1), (0, 7), (0, 8), (0, 9), (0, 16), (0, 17), (0, 100), (3, 11), (3, 12), (9, 8), (-1, 20), (0, int.MaxValue), (0, int.MinValue), (int.MinValue, int.MinValue + 3), (2, int.MaxValue)
  ];

  /// <summary>Where the sides differ: nowhere, or from this place of the second on.</summary>
  private static readonly int[] _differences = [-1, 0, 1, 6, 7, 8, 9, 15, 16, 20];

  private static IrType TypeOf(Holder holder, IrType element) => holder switch { Holder.Array => IrType.Array(element), Holder.View => IrType.ReadOnlySpan(element), _ => IrType.List(element) };

  private static IrExpr Element(IrExpr bytes, IrExpr index) => bytes.Type.IsList ? new IrCollection(IrCollectionOp.ListGet, bytes.Type.Element!, [bytes, index]) : new IrArrayLoad(bytes, index);

  private static IrExpr Wide(IrExpr value) => new IrConvert(IrType.I32, value);

  private static IrBinary Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  /// <summary>The index as the JavaScript frontend leaves it: a sum of 64 bits that has to fit in 32.</summary>
  private static IrConvert Checked(IrExpr start, IrExpr count) => new(IrType.I32, Add(new IrConvert(IrType.I64, start), new IrConvert(IrType.I64, count)), IrConversion.Trap);

  private static IrFunction Length(string name, IrType left, IrType right, Form form, bool isChecked) {
    var (a, x, b, y, n, max) = (L("a", left), L("x", IrType.I32), L("b", right), L("y", IrType.I32), L("n", IrType.I32), L("max", IrType.I32));
    var equal = Bin(IrBinaryOp.Equal,
      Wide(Element(R(a), isChecked ? Checked(R(x), R(n)) : Add(R(x), R(n)))),
      Wide(Element(R(b), isChecked ? Checked(R(y), R(n)) : Add(R(n), R(y)))));
    var condition = Bin(IrBinaryOp.LogicalAnd, form == Form.Reversed ? Bin(IrBinaryOp.Greater, R(max), R(n)) : Bin(IrBinaryOp.Less, R(n), R(max)), equal);
    var next = new IrAssign(n, Add(R(n), I(1)));
    var step = new IrExprStmt(new IrStep(R(n), true, true, false));
    return Function(name, IrType.I32, [a, x, b, y, n, max], form switch {
      Form.WhileStep => new IrWhile(condition, Block(Block(step))),
      Form.For => new IrFor(condition, Block(), Block(step)),
      // Two steps of a half are no step of one: the loop of the same meaning that keeps its form.
      Form.Plain => new IrWhile(condition, Block(new IrAssign(n, Add(R(n), I(3))), new IrAssign(n, Add(R(n), I(-2))))),
      _ => new IrWhile(condition, Block(next))
    }, new IrReturn(R(n)));
  }

  private static IrModule Lengths(IrType element, bool isChecked, params Form[] forms) => new("Match", [..
    from left in Enum.GetValues<Holder>()
    from right in Enum.GetValues<Holder>()
    from form in forms
    select Length($"{left}_{right}_{form}", TypeOf(left, element), TypeOf(right, element), form, isChecked)]);

  private static string Names<T>(IEnumerable<T> values) => string.Join(", ", values);

  /// <summary>Calls every function with every combination and prints what it returns or the class of what it throws.</summary>
  private static string Harness => $$"""
    import java.lang.reflect.*;
    import java.util.*;
    public class Harness {
      static Object holder(Class<?> type, byte[] bytes) throws Exception {
        if (type == byte[].class) return bytes;
        if (type.getSimpleName().endsWith("List")) return type.getMethod("of", byte[].class).invoke(null, (Object) bytes);
        // Three bytes more on each side, equal ones, which no check of the array alone would keep out.
        byte[] more = new byte[bytes.length + 6];
        System.arraycopy(bytes, 0, more, 3, bytes.length);
        return type.getConstructor(byte[].class, int.class, int.class).newInstance(more, 3, bytes.length);
      }
      public static void main(String[] args) throws Exception {
        int[][] sizes = { {{Names(_sizes.Select(size => $"{{{size.A}, {size.B}}}"))}} };
        int[][] starts = { {{Names(_starts.Select(start => $"{{{start.X}, {start.Y}}}"))}} };
        int[][] counts = { {{Names(_counts.Select(count => $"{{{count.First}, {count.Limit}}}"))}} };
        int[] differences = { {{Names(_differences)}} };
        StringBuilder out = new StringBuilder();
        Method[] methods = Match.class.getMethods();
        Arrays.sort(methods, Comparator.comparing(Method::getName));
        for (Method method : methods) {
          if (method.getDeclaringClass() != Match.class) continue;
          out.append(method.getName());
          Class<?>[] types = method.getParameterTypes();
          for (int[] size : sizes) for (int[] start : starts) for (int difference : differences) {
            byte[] a = new byte[size[0]], b = new byte[size[1]];
            for (int at = 0; at < a.length; at++) a[at] = (byte) (0x7E + (at - start[0]) % 5);
            for (int at = 0; at < b.length; at++) b[at] = (byte) ((0x7E + (at - start[1]) % 5) ^ (at == difference ? 0x80 : 0));
            Object left = holder(types[0], a), right = holder(types[2], b);
            for (int[] count : counts) {
              String result;
              try {
                result = method.invoke(null, left, start[0], right, start[1], count[0], count[1]).toString();
              } catch (InvocationTargetException e) {
                result = args.length == 0 ? "!" : e.getCause().toString();
              }
              out.append(' ').append(result);
            }
          }
          out.append('\n');
        }
        System.out.print(out);
      }
    }
    """;

  /// <summary>What a function has to give, from the same loop over arrays of .NET.</summary>
  private static string Expected(string name, bool isSigned) {
    var text = new StringBuilder(name);
    foreach (var (sizeA, sizeB) in _sizes)
      foreach (var (x, y) in _starts)
        foreach (var difference in _differences) {
          var a = Enumerable.Range(0, sizeA).Select(at => unchecked((byte)(0x7E + (at - x) % 5))).ToArray();
          var b = Enumerable.Range(0, sizeB).Select(at => unchecked((byte)((0x7E + (at - y) % 5) ^ (at == difference ? 0x80 : 0)))).ToArray();
          foreach (var (first, limit) in _counts) {
            var n = first;
            try {
              while (n < limit && (isSigned ? (sbyte)a[unchecked(x + n)] == (sbyte)b[unchecked(y + n)] : a[unchecked(x + n)] == b[unchecked(y + n)]))
                ++n;
              text.Append(' ').Append(n);
            } catch (IndexOutOfRangeException) {
              text.Append(" !");
            }
          }
        }

    return text.ToString();
  }

  private static bool HasCall(IrModule module, JvmProfile? profile = null, string call = Call)
    => JvmEmitter.Emit(module, profile ?? JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }).Any(file => Encoding.Latin1.GetString(file.BinaryContent!).Contains(call, StringComparison.Ordinal));

  // --------------------------------------------------------- Values

  /// <summary>Test design 1 to 4 and 6: every holder with every other, both signs, both forms of an index.</summary>
  [Category("Slow")]
  [TestCase(false, false)]
  [TestCase(false, true)]
  [TestCase(true, false)]
  [TestCase(true, true)]
  public void TheLength_IsThatOfDotNet(bool isSigned, bool isChecked) {
    var module = Lengths(isSigned ? IrType.I8 : IrType.U8, isChecked, isChecked ? [Form.While] : [Form.While, Form.WhileStep, Form.For, Form.Reversed]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var lines = RunHarness(JvmEmitter.Emit(module), Harness).Split('\n');
    Assert.That(lines, Is.EqualTo(module.Functions.Select(function => function.Name).Order(StringComparer.Ordinal).Select(name => Expected(name, isSigned))));
  }

  /// <summary>Test design 3 and 7: what is thrown is what the loop without the call throws, its text included.</summary>
  [Category("Slow")]
  [TestCase(false)]
  [TestCase(true)]
  public void AnIndexOutside_ThrowsWhatTheLoopThrows(bool isChecked) {
    var module = Lengths(IrType.U8, isChecked, Form.While, Form.Plain);
    var lines = RunHarness(JvmEmitter.Emit(module), Harness.Replace("args.length == 0", "args.length > 0", StringComparison.Ordinal)).Split('\n').ToDictionary(line => line[..line.IndexOf(' ')], line => line[line.IndexOf(' ')..]);
    Assert.That(lines, Has.Count.EqualTo(18));
    foreach (var (name, line) in lines.Where(line => line.Key.EndsWith("_While", StringComparison.Ordinal)))
      Assert.That(line, Does.Contain("Exception").And.EqualTo(lines[name.Replace("_While", "_Plain", StringComparison.Ordinal)]), name);
  }

  /// <summary>Test design 6: both sides in one array, overlapping or the same place, as a run is measured.</summary>
  [Test]
  public void TwoPlacesOfOneArray_AreCompared() {
    var (data, x, y, max, n) = (L("data", IrType.Array(IrType.U8)), L("x", IrType.I32), L("y", IrType.I32), L("max", IrType.I32), L("n", IrType.I32));
    var loop = new IrWhile(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Less, R(n), R(max)), Bin(IrBinaryOp.Equal, Wide(Element(R(data), Add(R(x), R(n)))), Wide(Element(R(data), Add(R(y), R(n)))))), Block(new IrAssign(n, Add(I(1), R(n)))));
    var module = new IrModule("Match", [Function("Run", IrType.I32, [data, x, y, max], new IrDeclare(n, I(0)), loop, new IrReturn(R(n)))]);
    Assert.That(HasCall(module), Is.True);
    Assert.That(RunHarness(JvmEmitter.Emit(module), """
      public class Harness {
        public static void main(String[] args) {
          byte[] data = new byte[40];
          data[30] = 1;
          System.out.println(Match.Run(data, 0, 1, 39) + " " + Match.Run(data, 5, 5, 35) + " " + Match.Run(data, 31, 32, 8));
        }
      }
      """), Is.EqualTo("29 35 8"));
  }

  /// <summary>Test design 1 and 4: a start of 64 bits, also one that fits in 32 only after the count is added, and one that never does.</summary>
  [Test]
  public void AStartOf64Bits_IsReadWhereItFits() {
    var (data, x, y, max) = (L("data", IrType.Array(IrType.U8)), L("x", IrType.I64), L("y", IrType.I64), L("max", IrType.I32));
    var n = L("n", IrType.I32);
    var index = new IrConvert(IrType.I32, Add(R(x), new IrConvert(IrType.I64, R(n))), IrConversion.Trap);
    var loop = new IrWhile(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Less, R(n), R(max)), Bin(IrBinaryOp.Equal, Wide(Element(R(data), index)), Wide(Element(R(data), index with { Operand = Add(new IrConvert(IrType.I64, R(n)), R(y)) })))), Block(new IrAssign(n, Add(R(n), I(1)))));
    var module = new IrModule("Match", [Function("Run", IrType.I32, [data, x, y, n, max], loop, new IrReturn(R(n)))]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(HasCall(module), Is.True);
    Assert.That(RunHarness(JvmEmitter.Emit(module), """
      public class Harness {
        static String run(byte[] data, long x, int n, int max) {
          try { return "" + Match.Run(data, x, 0L, n, max); } catch (RuntimeException e) { return "!"; }
        }
        public static void main(String[] args) {
          byte[] data = new byte[40];
          data[30] = 1;
          System.out.println(run(data, 1L, 0, 39) + " " + run(data, -4L, 4, 20) + " " + run(data, 1L << 32, 0, 20) + " " + run(data, 1L << 32, 0, 0) + " " + run(data, -1L << 40, 0, 20));
        }
      }
      """), Is.EqualTo("29 20 ! 0 !"));
  }

  /// <summary>How a loop around the match moves the place on.</summary>
  private static readonly Dictionary<string, (bool IsScan, Func<IrLocal, IrLocal, IrExpr, IrBlock, IrStmt> Around)> _arounds = new() {
    ["a step on"] = (true, (x, _, condition, body) => new IrFor(condition, body, Block(new IrAssign(x, Add(R(x), I(1)))))),
    ["an increment"] = (true, (x, _, condition, body) => new IrFor(condition, body, Block(new IrExprStmt(new IrStep(R(x), true, true, false))))),
    ["a step back"] = (true, (x, _, condition, body) => new IrFor(condition, body, Block(new IrAssign(x, Bin(IrBinaryOp.Subtract, R(x), I(1)))))),
    ["the place on the right"] = (true, (_, y, condition, body) => new IrFor(condition, body, Block(new IrAssign(y, Add(R(y), I(1)))))),
    ["a step of two back"] = (false, (x, _, condition, body) => new IrFor(condition, body, Block(new IrAssign(x, Bin(IrBinaryOp.Subtract, R(x), I(2)))))),
    ["a place from another"] = (false, (x, y, condition, body) => new IrFor(condition, body, Block(new IrAssign(x, Bin(IrBinaryOp.Subtract, R(y), I(1)))))),
    ["a place from a call"] = (false, (x, _, condition, body) => new IrFor(condition, body, Block(new IrAssign(x, new IrCall("Next", IrType.I32, []))))),
    ["a while that steps last"] = (true, (x, _, condition, body) => new IrWhile(condition, Block(body, new IrAssign(x, Add(R(x), I(1)))))),
    ["a while that steps under a condition"] = (false, (x, _, condition, body) => new IrWhile(condition, Block(body, new IrIf(Bin(IrBinaryOp.Greater, R(x), I(0)), Block(new IrAssign(x, Add(R(x), I(1)))), null)))),
    ["a do in a for"] = (false, (x, _, condition, body) => new IrFor(condition, Block(new IrDoWhile(body, B(false))), Block(new IrAssign(x, Add(R(x), I(1)))))),
    ["a for that is over"] = (true, (x, _, condition, body) => new IrFor(condition, Block(new IrWhile(B(false), Block()), new IrFor(B(false), Block(), Block()), new IrDoWhile(Block(), B(false)), body), Block(new IrAssign(x, Add(R(x), I(1))))))
  };

  /// <summary>A place of 64 bits, as the JavaScript frontend infers it from a difference, is tried one after the other as well.</summary>
  [Test]
  public void ASearchOverPlacesOf64Bits_IsAScan() {
    var (data, x, y, n, end) = (L("data", IrType.Array(IrType.U8)), L("x", IrType.I64), L("y", IrType.I32), L("n", IrType.I32), L("end", IrType.I64));
    var index = new IrConvert(IrType.I32, Add(Bin(IrBinaryOp.Subtract, R(x), I64(1)), new IrConvert(IrType.I64, R(n))), IrConversion.Trap);
    var match = new IrWhile(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Less, R(n), I(12)), Bin(IrBinaryOp.Equal, Wide(Element(R(data), index)), Wide(Element(R(data), Add(R(y), R(n)))))), Block(new IrAssign(n, Add(R(n), I(1)))));
    var module = new IrModule("Match", [Function("Run", IrType.I32, [data, x, y, end], new IrDeclare(n, I(0)), new IrFor(Bin(IrBinaryOp.Less, R(x), R(end)), Block(match), Block(new IrAssign(x, Add(R(x), I64(1))))), new IrReturn(R(n)))]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(HasCall(module, call: Call + "AA_scan"), Is.True);
  }

  private static IEnumerable<string> AroundNames => _arounds.Keys;

  /// <summary>Only a search that tries one place after the other compares the first byte alone; the lengths are those of the loop alone, as Java 8 has it.</summary>
  [TestCaseSource(nameof(AroundNames))]
  public void ASearch_ComparesTheFirstByteAloneWhereItTriesEveryPlace(string name) {
    var (isScan, around) = _arounds[name];
    var (data, x, y, n, lengths, tries) = (L("data", IrType.Array(IrType.U8)), L("x", IrType.I32), L("y", IrType.I32), L("n", IrType.I32), L("lengths", IrType.I32), L("tries", IrType.I32));
    var match = new IrWhile(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Less, R(n), I(12)), Bin(IrBinaryOp.Equal, Wide(Element(R(data), Add(R(x), R(n)))), Wide(Element(R(data), Add(R(y), R(n)))))), Block(new IrAssign(n, Add(R(n), I(1)))));
    var body = Block(new IrAssign(n, I(0)), match, new IrAssign(lengths, Add(Bin(IrBinaryOp.Multiply, R(lengths), I(13)), R(n))), new IrAssign(tries, Add(R(tries), I(1))));
    var module = new IrModule("Match", [
      Function("Next", IrType.I32, [], new IrGlobalAssign(_seen, Add(new IrGlobalRef(_seen), I(3))), new IrReturn(new IrGlobalRef(_seen))),
      Function("Run", IrType.I32, [data, x, y], new IrDeclare(n, I(0)), new IrDeclare(lengths, I(0)), new IrDeclare(tries, I(0)), around(x, y, Bin(IrBinaryOp.Less, R(tries), I(4)), body), new IrReturn(R(lengths)))
    ]) { Globals = [_seen] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(HasCall(module), Is.True);
    Assert.That(HasCall(module, call: Call + "AA_scan"), Is.EqualTo(isScan));
    const string harness = """
      public class Harness {
        public static void main(String[] args) {
          byte[] data = new byte[160];
          for (int at = 0; at < data.length; at++) data[at] = (byte) (at % 7 == 0 ? 1 : at % 7 == 3 ? 2 : 0);
          for (int x = 17; x < 24; x++) System.out.print(Match.Run(data, x, 41) + " ");
        }
      }
      """;
    var printed = RunHarness(JvmEmitter.Emit(module), harness);
    Assert.That(printed, Is.EqualTo(RunHarness(JvmEmitter.Emit(module, JvmProfile.Java8), harness)));
    Assert.That(printed.Split(' ').Distinct().Count(), Is.GreaterThan(3));
  }

  // --------------------------------------------------------- Forms

  /// <summary>Test design 1: every pair of holders has one method, however many loops call it.</summary>
  [Test]
  public void EveryPairOfHolders_HasItsMethod() {
    var text = string.Concat(JvmEmitter.Emit(Lengths(IrType.U8, false, Form.While, Form.For), JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }).Select(file => Encoding.Latin1.GetString(file.BinaryContent!)));
    foreach (var pair in new[] { "AA", "AV", "AL", "VA", "VV", "VL", "LA", "LV", "LL" })
      Assert.That(text.Split(Call + pair), Has.Length.EqualTo(2), pair);
  }

  /// <summary>Test design 8: Java 8 has no <c>VarHandle</c>.</summary>
  [Category("Slow")]
  [Test]
  public void Java8_KeepsTheLoop() {
    var module = Lengths(IrType.U8, false, Form.While);
    Assert.That(HasCall(module, JvmProfile.Java8), Is.False);
    Assert.That(RunHarness(JvmEmitter.Emit(module, JvmProfile.Java8), Harness).Split('\n'), Is.EqualTo(module.Functions.Select(function => function.Name).Order(StringComparer.Ordinal).Select(name => Expected(name, false))));
  }

  /// <summary>The parts of a loop one of which a case replaces.</summary>
  private sealed record Parts(IrLocal A, IrLocal X, IrLocal B, IrLocal Y, IrLocal N, IrLocal Max) {
    public IrExpr Bound { get; init; } = Bin(IrBinaryOp.Less, R(N), R(Max));
    public IrExpr Left { get; init; } = Element(R(A), Add(R(X), R(N)));
    public IrExpr Right { get; init; } = Element(R(B), Add(R(Y), R(N)));
    public IrBinaryOp Joined { get; init; } = IrBinaryOp.LogicalAnd;
    public IrBinaryOp Compared { get; init; } = IrBinaryOp.Equal;
    public IrStmt[] Body { get; init; } = [new IrAssign(N, Add(R(N), I(1)))];
  }

  private static readonly IrGlobal _seen = new("seen", IrType.I32, I(0));
  private static readonly IrGlobal _table = new("table", IrType.Array(IrType.U8), new IrNewArray(IrType.Array(IrType.U8), I(2)));
  private static readonly IrGlobal _shared = new("shared", IrType.I32, I(0)) { IsVolatile = true };

  private static readonly IrGlobal _steps = new("steps", IrType.Array(IrType.I32), new IrNewArray(IrType.Array(IrType.I32), I(1)));

  private static IrExpr Next => new IrCall("Next", IrType.I32, []);

  private static readonly Dictionary<string, (bool HasCall, Func<Parts, Parts> Change)> _cases = new() {
    ["as it is"] = (true, parts => parts),
    ["the count itself as index"] = (true, parts => parts with { Left = Element(R(parts.A), R(parts.N)) }),
    ["a start of several parts"] = (true, parts => parts with { Left = Element(R(parts.A), Add(Bin(IrBinaryOp.Subtract, R(parts.X), R(parts.Y)), R(parts.N))) }),
    ["a start with a narrow part"] = (true, parts => parts with { Left = Element(R(parts.A), Add(new IrConvert(IrType.I32, new IrConvert(IrType.U8, R(parts.X))), R(parts.N))) }),
    ["a checked sum"] = (true, parts => parts with { Left = Element(R(parts.A), Bin(IrBinaryOp.AddChecked, R(parts.X), R(parts.N))) }),
    ["a start in a variable of the module"] = (true, parts => parts with { Left = Element(R(parts.A), Add(new IrGlobalRef(_seen), R(parts.N))) }),
    ["bytes in a variable of the module"] = (true, parts => parts with { Left = Element(new IrGlobalRef(_table), Add(R(parts.X), R(parts.N))) }),
    ["a limit that is a length"] = (true, parts => parts with { Bound = Bin(IrBinaryOp.Less, R(parts.N), new IrArrayLength(R(parts.A))) }),
    ["a limit that is a difference to a length"] = (true, parts => parts with { Bound = Bin(IrBinaryOp.Less, R(parts.N), Bin(IrBinaryOp.Subtract, new IrArrayLength(R(parts.A)), R(parts.X))) }),

    ["a limit that is reached"] = (false, parts => parts with { Bound = Bin(IrBinaryOp.LessOrEqual, R(parts.N), R(parts.Max)) }),
    ["a limit of something else"] = (false, parts => parts with { Bound = Bin(IrBinaryOp.Less, R(parts.X), R(parts.Max)) }),
    ["a limit that is the count"] = (false, parts => parts with { Bound = Bin(IrBinaryOp.Less, R(parts.N), Bin(IrBinaryOp.Multiply, R(parts.N), R(parts.Max))) }),
    ["a limit that is no comparison"] = (false, parts => parts with { Bound = B(true) }),
    ["a limit with an effect"] = (false, parts => parts with { Bound = Bin(IrBinaryOp.Less, R(parts.N), Next) }),
    ["either condition"] = (false, parts => parts with { Joined = IrBinaryOp.LogicalOr }),
    ["bytes that differ"] = (false, parts => parts with { Compared = IrBinaryOp.NotEqual }),
    ["a byte and a constant"] = (false, parts => parts with { Right = C(IrType.U8, 7) }),
    ["a narrower comparison"] = (false, parts => parts with { Left = new IrConvert(IrType.I8, parts.Left), Right = new IrConvert(IrType.I8, parts.Right) }),
    ["another stride"] = (false, parts => parts with { Left = Element(R(parts.A), Add(R(parts.X), Bin(IrBinaryOp.Multiply, R(parts.N), I(2)))) }),
    ["one place on the left"] = (false, parts => parts with { Left = Element(R(parts.A), R(parts.X)) }),
    ["one place on the right"] = (false, parts => parts with { Right = Element(R(parts.B), R(parts.Y)) }),
    ["backwards"] = (false, parts => parts with { Left = Element(R(parts.A), Bin(IrBinaryOp.Subtract, R(parts.X), R(parts.N))) }),
    ["a start with the count in it"] = (false, parts => parts with { Left = Element(R(parts.A), Add(R(parts.N), R(parts.N))) }),
    ["a start that may throw"] = (false, parts => parts with { Left = Element(R(parts.A), Add(Bin(IrBinaryOp.Divide, R(parts.X), R(parts.Y)), R(parts.N))) }),
    ["a start with an effect"] = (false, parts => parts with { Left = Element(R(parts.A), Add(Next, R(parts.N))) }),
    ["a start others may write"] = (false, parts => parts with { Left = Element(R(parts.A), Add(new IrGlobalRef(_shared), R(parts.N))) }),
    ["a start that has to fit"] = (false, parts => parts with { Left = Element(R(parts.A), Add(new IrConvert(IrType.I32, new IrConvert(IrType.I64, R(parts.X)), IrConversion.Trap), R(parts.N))) }),
    ["a start that is a length"] = (false, parts => parts with { Left = Element(R(parts.A), Add(new IrArrayLength(R(parts.B)), R(parts.N))) }),
    ["a start that is a fraction"] = (false, parts => parts with { Left = Element(R(parts.A), Add(new IrConvert(IrType.I32, new IrConvert(IrType.F64, R(parts.X)), IrConversion.Saturate), R(parts.N))) }),
    ["bytes a call gives"] = (false, parts => parts with { Left = Element(new IrCall("Bytes", IrType.Array(IrType.U8), []), Add(R(parts.X), R(parts.N))) }),
    ["a step of two"] = (false, parts => parts with { Body = [new IrAssign(parts.N, Add(R(parts.N), I(2)))] }),
    ["a step of something else"] = (false, parts => parts with { Body = [new IrAssign(parts.X, Add(R(parts.X), I(1)))] }),
    ["a step from something else"] = (false, parts => parts with { Body = [new IrAssign(parts.N, Add(R(parts.X), I(1)))] }),
    ["a step back"] = (false, parts => parts with { Body = [new IrExprStmt(new IrStep(R(parts.N), false, false, false))] }),
    ["a step of another variable"] = (false, parts => parts with { Body = [new IrExprStmt(new IrStep(R(parts.X), true, false, false))] }),
    ["a step of an element"] = (false, parts => parts with { Body = [new IrExprStmt(new IrStep(new IrArrayLoad(new IrGlobalRef(_steps), I(0)), true, false, false))] }),
    ["an expression for a step"] = (false, parts => parts with { Body = [new IrExprStmt(Next)] }),
    ["no step"] = (false, parts => parts with { Body = [] }),
    ["an effect beside the step"] = (false, parts => parts with { Body = [.. parts.Body, new IrGlobalAssign(_seen, R(parts.N))] }),
    ["another statement for a step"] = (false, parts => parts with { Body = [new IrGlobalAssign(_seen, R(parts.N))] })
  };

  private static IEnumerable<string> CaseNames => _cases.Keys;

  /// <summary>Numbers of 8 and 16 bits are compared as 32.</summary>
  private static IrExpr Widened(IrExpr value) => value.Type.IsInteger && value.Type.Size < 4 ? Wide(value) : value;

  private static IrModule Case(Func<Parts, Parts> change, IrType element, IrType count) {
    var array = IrType.Array(element);
    var (a, b) = (L("a", array), L("b", array));
    var parts = change(new(a, L("x", IrType.I32), b, L("y", IrType.I32), L("n", count), L("max", count)));
    var loop = new IrWhile(Bin(parts.Joined, parts.Bound, Bin(parts.Compared, Widened(parts.Left), Widened(parts.Right))), Block(parts.Body));
    return new("Match", [
      Function("Next", IrType.I32, [], new IrGlobalAssign(_seen, Add(new IrGlobalRef(_seen), I(1))), new IrReturn(new IrGlobalRef(_seen))),
      Function("Bytes", IrType.Array(IrType.U8), [], new IrReturn(new IrGlobalRef(_table))),
      Function("Length", count, [a, parts.X, b, parts.Y, parts.N, parts.Max], loop, new IrReturn(R(parts.N)))
    ]) { Globals = [_seen, _table, _shared, _steps] };
  }

  /// <summary>Test design 5: the loops that have the call, and those whose meaning a call in front could change.</summary>
  [TestCaseSource(nameof(CaseNames))]
  public void ALoop_HasTheCallWhereNothingElseHappens(string name) {
    var (hasCall, change) = _cases[name];
    var module = Case(change, IrType.U8, IrType.I32);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(HasCall(module), Is.EqualTo(hasCall));
  }

  /// <summary>Test design 1 and 5: the length of a list is a limit, but may throw and is no start.</summary>
  [Test]
  public void TheLengthOfAList_IsALimitAndNoStart([Values] bool isStart) {
    var function = Length("Length", IrType.List(IrType.U8), IrType.List(IrType.U8), Form.While, false);
    var (a, x, n) = (function.Parameters[0], function.Parameters[1], function.Parameters[4]);
    var loop = (IrWhile)function.Body.Statements[0];
    var condition = (IrBinary)loop.Condition;
    var count = new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(a)]);
    condition = isStart
      ? condition with { Right = Bin(IrBinaryOp.Equal, Wide(Element(R(a), Add(count, R(n)))), Wide(Element(R(a), Add(R(x), R(n))))) }
      : condition with { Left = Bin(IrBinaryOp.Less, R(n), count) };
    var module = new IrModule("Match", [function with { Body = Block(loop with { Condition = condition }, new IrReturn(R(n))) }]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(HasCall(module), Is.EqualTo(!isStart));
  }

  /// <summary>Test design 5: a view whose every access counts.</summary>
  [Test]
  public void AVolatileView_KeepsTheLoop()
    => Assert.That(HasCall(new("Match", [Length("Length", IrType.ReadOnlySpan(IrType.U8).Volatile(), IrType.Array(IrType.U8), Form.While, false)])), Is.False);

  /// <summary>Test design 5: elements of two bytes and truth values, whose array is no <c>byte[]</c>.</summary>
  [Test]
  public void ElementsThatAreNoBytes_KeepTheLoop([Values("i16", "i32", "bool")] string element)
    => Assert.That(HasCall(Case(parts => parts, element switch { "i16" => IrType.I16, "i32" => IrType.I32, _ => IrType.Bool }, IrType.I32)), Is.False);

  /// <summary>Test design 5: a count of 64 bits.</summary>
  [Test]
  public void ALongCount_KeepsTheLoop()
    => Assert.That(HasCall(Case(parts => parts with {
      Left = Element(R(parts.A), new IrConvert(IrType.I32, Add(new IrConvert(IrType.I64, R(parts.X)), R(parts.N)), IrConversion.Trap)),
      Right = Element(R(parts.B), new IrConvert(IrType.I32, Add(new IrConvert(IrType.I64, R(parts.Y)), R(parts.N)), IrConversion.Trap)),
      Body = [new IrAssign(parts.N, Add(R(parts.N), I64(1)))]
    }, IrType.U8, IrType.I64)), Is.False);

  /// <summary>Test design 5: bytes of one sign and of the other, which are equal as bits where they are not as numbers.</summary>
  [Test]
  public void BytesOfTwoSigns_KeepTheLoop() {
    var module = new IrModule("Match", [Length("Length", IrType.Array(IrType.U8), IrType.Array(IrType.I8), Form.While, false)]);
    Assert.That(HasCall(module), Is.False);
  }

  /// <summary>Test design 5: a count a closure shares lies in an object, not in the variable of the method.</summary>
  [Test]
  public void ACountAClosureShares_KeepsTheLoop() {
    var function = Length("Length", IrType.Array(IrType.U8), IrType.Array(IrType.U8), Form.While, false);
    var n = function.Parameters[4];
    var type = IrType.Function(IrType.I32);
    var read = L("read", type);
    var body = Block([new IrDeclare(read, new IrLambda(type, [n], [], [], Block(new IrReturn(R(n))))), .. function.Body.Statements.SkipLast(1), new IrReturn(new IrInvoke(IrType.I32, R(read), []))]);
    var module = new IrModule("Match", [function with { Body = body, Locals = [.. function.Locals, read] }]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(HasCall(module), Is.False);
  }

  /// <summary>
  /// Test design 1 and 5: bytes, start and limit in fields of the object a method is called on, which is never null. The first
  /// parameter of a static method may be, which the loop only finds behind the limit. A volatile field is read in every pass.
  /// </summary>
  [Test]
  public void FieldsOfTheReceiver_MayBeReadFirst([Values] bool isStatic, [Values] bool isVolatile) {
    var (data, from, max) = (new IrField("data", IrType.Array(IrType.U8), false), new IrField("from", IrType.I32, false) { IsVolatile = isVolatile }, new IrField("max", IrType.I32, false));
    var type = new IrClassType("Window");
    type.Define([data, from, max]);
    type.Inherit(null, []);
    var (self, at, n) = (L("self", IrType.Object(type)), L("at", IrType.I32), L("n", IrType.I32));
    IrExpr Field(IrField field) => new IrFieldLoad(R(self), field);
    var loop = new IrWhile(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Less, R(n), isStatic ? R(at) : Field(max)),
      Bin(IrBinaryOp.Equal, Wide(Element(Field(data), Add(Field(from), R(n)))), Wide(Element(Field(data), Add(R(at), R(n)))))), Block(new IrAssign(n, Add(R(n), I(1)))));
    type.DefineMembers([], [new("Length", "Window.Length", isStatic), new("Zero", "Window.Zero", true)], [], []);
    var module = new IrModule("Match", [
      Function("Window.Length", IrType.I32, [self, at], new IrDeclare(n, I(0)), loop, new IrReturn(R(n))),
      Function("Window.Zero", IrType.I32, [], new IrReturn(I(0)))
    ]) { Types = [type] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(HasCall(module), Is.EqualTo(!isStatic && !isVolatile));
  }

}
