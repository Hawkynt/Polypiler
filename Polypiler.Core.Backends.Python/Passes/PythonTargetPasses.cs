using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Backends.Python.Syntax;
using Polypiler.Core.Optimize.Target;

namespace Polypiler.Core.Backends.Python.Passes;

/// <summary>The target passes of the Python backend, in the order they run.</summary>
public static class PythonTargetPasses {

  /// <summary>The pipeline the emitter runs between building the tree and printing it.</summary>
  public static TargetPipeline<PyModule, PythonProfile> Pipeline { get; } = new([new PythonMaskSimplification(), new PythonUnusedDeclarations()]);

  /// <summary>Every name an expression of a tree reads or calls.</summary>
  /// <param name="node">The tree.</param>
  /// <returns>The names.</returns>
  public static IEnumerable<string> Names(PyNode node) => PythonSyntaxRewriter.DescendantsAndSelf(node).OfType<PyName>().Select(name => name.Name);

}

/// <summary>
/// O0501, unused declaration removal in Python: a helper - of the backend or copied in from the
/// libraries - that nothing outside itself names any more is removed, and with it an <c>import</c>
/// whose module nothing names. It runs until nothing changes, so a helper only a removed helper called
/// goes as well. A function of the module's own is never removed: a private one may still be called by
/// a caller that reaches into the module.
/// </summary>
public sealed class PythonUnusedDeclarations : ITargetPass<PyModule, PythonProfile> {

  /// <inheritdoc/>
  public string Id => "O0501";

  /// <inheritdoc/>
  public string Name => "unused declaration removal";

  /// <inheritdoc/>
  public PyModule Run(PyModule tree, PythonProfile profile, Action<string> applied) {
    ArgumentNullException.ThrowIfNull(tree);
    ArgumentNullException.ThrowIfNull(applied);
    var body = tree.Body.ToList();
    while (true) {
      var unused = body.FirstOrDefault(statement => statement is PyFunctionDef { IsHelper: true } helper
        && !body.Where(other => !ReferenceEquals(other, helper)).SelectMany(PythonTargetPasses.Names).Contains(helper.Name));
      unused ??= body.FirstOrDefault(statement => statement is PyImport import && !body.SelectMany(PythonTargetPasses.Names).Contains(import.Module));
      if (unused is null)
        break;

      applied(unused is PyFunctionDef function ? $"removed the helper {function.Name}, which nothing calls" : $"removed the import of {((PyImport)unused).Module}, which nothing uses");
      var index = body.IndexOf(unused);
      body.RemoveAt(index);
      // The statement that follows takes over the blank lines in front of the removed one.
      if (index < body.Count && index > 0)
        body[index] = body[index] with { Leading = body[index].Leading.BlankLines >= unused.Leading.BlankLines ? body[index].Leading : unused.Leading };
    }

    return body.Count == tree.Body.Count ? tree : tree with { Body = body };
  }

}

/// <summary>
/// O0502, mask simplification in Python: a value masked with a constant <c>m &gt;= 0</c> keeps only its
/// lowest <c>d</c> bits, <c>d</c> the bit length of <c>m</c>, and those bits of a sum, a difference, a
/// product, a bitwise operator, a shift left (of its left operand), a negation or a complement depend
/// only on the lowest <c>d</c> bits of the operands. Below such a mask the pass leaves out what does not
/// change them: the conversion to a signed width of at least <c>d</c> bits, <c>((x &amp; M) ^ S) - S</c>
/// (two's complement modulo 2^w), and a mask whose lowest <c>d</c> bits are all set; two constant masks
/// become one. <c>(s32(a) * s32(b)) &amp; 0xFFFFFFFF</c> is <c>(a * b) &amp; 0xFFFFFFFF</c>. The signed reading of a
/// value a mask keeps below its sign bit is the value: <c>s32(x &amp; 1)</c> is <c>x &amp; 1</c>.
/// </summary>
public sealed class PythonMaskSimplification : ITargetPass<PyModule, PythonProfile> {

  /// <inheritdoc/>
  public string Id => "O0502";

  /// <inheritdoc/>
  public string Name => "mask simplification";

  /// <inheritdoc/>
  public PyModule Run(PyModule tree, PythonProfile profile, Action<string> applied) {
    ArgumentNullException.ThrowIfNull(tree);
    ArgumentNullException.ThrowIfNull(applied);
    var changes = 0;
    var rewritten = PythonSyntaxRewriter.Rewrite(tree, node => {
      if (InRange(node) is { } value) {
        ++changes;
        return value;
      }

      if (node is not PyBinary { Operator: "&", Right: PyInt { Value.Sign: >= 0 } mask } masked)
        return node;

      var simplified = Simplified(masked, mask);
      if (ReferenceEquals(simplified, masked))
        return node;

      ++changes;
      return simplified;
    });
    if (changes > 0)
      applied($"{changes} masked expressions");

    return rewritten;
  }

  private static PyBinary Simplified(PyBinary masked, PyInt mask) {
    var (value, kept) = (masked.Left, mask);
    // (x & c1) & c2 is x & (c1 & c2).
    while (value is PyBinary { Operator: "&", Right: PyInt { Value.Sign: >= 0 } inner } nested) {
      var both = inner.Value & kept.Value;
      kept = both == kept.Value ? kept : both == inner.Value ? inner : new PyInt(both);
      value = nested.Left;
    }

    var bits = (int)kept.Value.GetBitLength();
    var demanded = Demanded(value, bits);
    return ReferenceEquals(demanded, masked.Left) && ReferenceEquals(kept, mask) ? masked : new PyBinary(demanded, "&", kept);
  }

  /// <summary>An expression with the same lowest bits as the given one, without what does not change them.</summary>
  private static PyExpression Demanded(PyExpression expression, int bits) {
    if (Signed(expression) is { } signed && signed.Width >= bits)
      return Demanded(signed.Value, bits);

    var low = (BigInteger.One << bits) - 1;
    switch (expression) {
      case PyBinary { Operator: "&", Right: PyInt { Value.Sign: >= 0 } mask } masked when (mask.Value & low) == low:
        return Demanded(masked.Left, bits);
      case PyBinary { Operator: "+" or "-" or "*" or "&" or "|" or "^" } binary:
        var (left, right) = (Demanded(binary.Left, bits), Demanded(binary.Right, bits));
        return ReferenceEquals(left, binary.Left) && ReferenceEquals(right, binary.Right) ? binary : binary with { Left = left, Right = right };
      case PyBinary { Operator: "<<" } shift:
        var shifted = Demanded(shift.Left, bits);
        return ReferenceEquals(shifted, shift.Left) ? shift : shift with { Left = shifted };
      case PyUnary { Operator: "-" or "~" } unary:
        var operand = Demanded(unary.Operand, bits);
        return ReferenceEquals(operand, unary.Operand) ? unary : unary with { Operand = operand };
      default:
        return expression;
    }
  }

  /// <summary>
  /// The value of <c>(v ^ S) - S</c>, the signed reading of a width, where a mask keeps <c>v</c> below <c>S</c>:
  /// such a value has no sign bit, so the reading leaves it as it is (#3648) - <c>((d &gt;&gt; s) &amp; 1)</c> as lzma's decoder
  /// takes a bit. <see langword="null"/> for anything else.
  /// </summary>
  private static PyExpression? InRange(PyNode node)
    => node is PyBinary { Operator: "-", Left: PyBinary { Operator: "^", Left: var value, Right: PyInt flip }, Right: PyInt sign }
      && flip.Value == sign.Value && sign.Value.Sign > 0 && sign.Value.IsPowerOfTwo && Bound(value) < sign.Value ? value : null;

  /// <summary>The largest value a chain of constant masks lets through; <see langword="null"/> where the expression is no mask.</summary>
  private static BigInteger? Bound(PyExpression expression)
    => expression is PyBinary { Operator: "&", Right: PyInt { Value.Sign: >= 0 } mask } masked
      ? BigInteger.Min(mask.Value, Bound(masked.Left) ?? mask.Value)
      : null;

  /// <summary>The value and the width of <c>((x &amp; (2^w - 1)) ^ 2^(w-1)) - 2^(w-1)</c>; <see langword="null"/> for anything else.</summary>
  private static (PyExpression Value, int Width)? Signed(PyExpression expression) {
    if (expression is not PyBinary { Operator: "-", Left: PyBinary { Operator: "^", Left: PyBinary { Operator: "&", Right: PyInt mask } masked, Right: PyInt flip }, Right: PyInt sign })
      return null;

    var width = (int)mask.Value.GetBitLength();
    var top = BigInteger.One << (width - 1);
    return width > 0 && mask.Value == (BigInteger.One << width) - 1 && flip.Value == top && sign.Value == top ? (masked.Left, width) : null;
  }

}
