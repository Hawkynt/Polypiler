using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Python.Passes;
using Polypiler.Core.Backends.Python.Printing;
using Polypiler.Core.Backends.Python.Syntax;

namespace Polypiler.Tests.Backends.Python;

/// <summary>
/// #2558, O0502: below a constant mask the conversions to a signed width and the masks that keep every
/// bit the outer mask keeps are left out; what changes the kept bits stays. Every case is also computed
/// by CPython's rules in C#: the simplified expression gives the same value for operands around the
/// boundaries of 32 bits.
/// </summary>
[TestFixture]
public sealed class PythonMaskSimplificationTests {

  private static PyInt N(BigInteger value) => new(value);

  private static readonly PyName X = new("x");
  private static readonly PyName Y = new("y");

  /// <summary><c>((v &amp; (2^w - 1)) ^ 2^(w-1)) - 2^(w-1)</c>, the signed reading of the low w bits.</summary>
  private static PyExpression Signed(PyExpression value, int width = 32)
    => new PyBinary(new PyBinary(new PyBinary(value, "&", N((BigInteger.One << width) - 1)), "^", N(BigInteger.One << (width - 1))), "-", N(BigInteger.One << (width - 1)));

  private static PyExpression Masked(PyExpression value, BigInteger mask) => new PyBinary(value, "&", N(mask));

  private static (string Text, List<string> Applied) Run(PyExpression expression) {
    var applied = new List<string>();
    var module = new PyModule([], [new PyReturn(expression)]);
    var result = new PythonMaskSimplification().Run(module, PythonProfile.Default, applied.Add);
    return (PythonPrinter.Print(((PyReturn)result.Body[0]).Value!), applied);
  }

  /// <summary>Evaluates the small expression language of the tests as CPython would, with x and y bound.</summary>
  private static BigInteger Evaluate(PyExpression expression, BigInteger x, BigInteger y) => expression switch {
    PyInt literal => literal.Value,
    PyName { Name: "x" } => x,
    PyName => y,
    PyUnary { Operator: "-" } unary => -Evaluate(unary.Operand, x, y),
    PyUnary unary => -Evaluate(unary.Operand, x, y) - 1,
    PyBinary binary => binary.Operator switch {
      "+" => Evaluate(binary.Left, x, y) + Evaluate(binary.Right, x, y),
      "-" => Evaluate(binary.Left, x, y) - Evaluate(binary.Right, x, y),
      "*" => Evaluate(binary.Left, x, y) * Evaluate(binary.Right, x, y),
      "&" => Evaluate(binary.Left, x, y) & Evaluate(binary.Right, x, y),
      "|" => Evaluate(binary.Left, x, y) | Evaluate(binary.Right, x, y),
      "^" => Evaluate(binary.Left, x, y) ^ Evaluate(binary.Right, x, y),
      "<<" => Evaluate(binary.Left, x, y) << (int)Evaluate(binary.Right, x, y),
      _ => Evaluate(binary.Left, x, y) >> (int)Evaluate(binary.Right, x, y)
    },
    _ => throw new System.ArgumentException(expression.ToString())
  };

  private static readonly BigInteger[] Operands = [0, 1, 0x7FFFFFFF, 0x80000000, 0xFFFFFFFF, 0x100000000, -1, -0x80000000, 0x123456789AB];

  private static void SameValues(PyExpression before) {
    var module = new PythonMaskSimplification().Run(new PyModule([], [new PyReturn(before)]), PythonProfile.Default, _ => { });
    var after = ((PyReturn)module.Body[0]).Value!;
    foreach (var x in Operands)
      foreach (var y in Operands)
        Assert.That(Evaluate(after, x, y), Is.EqualTo(Evaluate(before, x, y)), $"x = {x}, y = {y}: {PythonPrinter.Print(before)}");
  }

  [Test]
  public void AProductOfSignedWords_MaskedTo32Bits_LosesTheConversions() {
    var product = Masked(new PyBinary(Signed(X), "*", Signed(Y)), 0xFFFFFFFF);
    Assert.That(Run(product), Is.EqualTo(("(x * y) & 4294967295", new List<string> { "1 masked expressions" })));
    SameValues(product);
  }

  [TestCase("+")]
  [TestCase("-")]
  [TestCase("^")]
  [TestCase("|")]
  [TestCase("&")]
  public void EveryOperatorThatKeepsTheLowBits_LosesTheConversionsOfItsOperands(string op) {
    var expression = Masked(new PyBinary(Signed(X), op, Masked(Y, 0xFFFFFFFF)), 0xFF);
    Assert.That(Run(expression).Text, Is.EqualTo($"(x {op} y) & 255".Replace("(x & y) & 255", "x & y & 255")));
    SameValues(expression);
  }

  [Test]
  public void AShiftLeft_LosesTheConversionOfWhatItShifts_ButNotOfTheCount() {
    var expression = Masked(new PyBinary(Signed(X), "<<", Masked(N(3), 31)), 0xFFFFFFFF);
    Assert.That(Run(expression).Text, Is.EqualTo("(x << (3 & 31)) & 4294967295"));
    SameValues(expression);
  }

  [Test]
  public void NegationAndComplement_LoseTheConversion_AndTwoMasksBecomeOne() {
    Assert.That(Run(Masked(new PyUnary("~", Signed(X)), 0xFFFFFFFF)).Text, Is.EqualTo("~x & 4294967295"));
    Assert.That(Run(Masked(new PyUnary("-", Signed(X)), 0xFFFF)).Text, Is.EqualTo("-x & 65535"));
    var twice = Masked(Masked(Masked(Signed(X), 0xFFFFFFFF), 255), 0xFFFFFFFF);
    Assert.That(Run(twice).Text, Is.EqualTo("x & 255"));
    SameValues(twice);
    // The outer mask the narrower one: it is the one kept; 0x0F of 0xF0 keeps nothing but the constant 0.
    Assert.That(Run(Masked(Masked(X, 0xFFFFFFFF), 255)).Text, Is.EqualTo("x & 255"));
    Assert.That(Run(Masked(Masked(X, 0xF0), 0x0F)).Text, Is.EqualTo("x & 0"));
  }

  [Test]
  public void WhatChangesTheKeptBits_Stays() {
    // A wider mask than the conversion keeps: the sign bits matter.
    var wider = Masked(Signed(X), 0x1FFFFFFFF);
    Assert.That(Run(wider).Applied, Is.Empty);
    SameValues(wider);
    // A shift right brings higher bits down; a mask that clears a low bit keeps it.
    var right = Masked(new PyBinary(Signed(X), ">>", N(4)), 0xFF);
    Assert.That(Run(right).Applied, Is.Empty);
    SameValues(right);
    var clears = Masked(new PyBinary(Masked(X, 0xFE), "+", Y), 0xFF);
    Assert.That(Run(clears).Applied, Is.Empty);
    SameValues(clears);
    // Not a conversion: the flip or the sign is another constant, or the mask is no 2^w - 1.
    foreach (var almost in new PyExpression[] {
      new PyBinary(new PyBinary(Masked(X, 0xFFFFFFFF), "^", N(0x40000000)), "-", N(0x80000000)),
      new PyBinary(new PyBinary(Masked(X, 0xFFFFFFFF), "^", N(0x80000000)), "-", N(0x40000000)),
      new PyBinary(new PyBinary(Masked(X, 0xFFFFFFFE), "^", N(0x80000000)), "-", N(0x80000000)),
      new PyBinary(new PyBinary(Masked(X, 0), "^", N(0)), "-", N(0)),
      new PyBinary(new PyBinary(new PyBinary(X, "|", Y), "^", N(1)), "-", N(1)),
      new PyBinary(X, "-", N(1))
    }) {
      // A mask inside may still go, the subtraction stays.
      Assert.That(Run(Masked(almost, 0xFF)).Text, Does.Contain(" - "), PythonPrinter.Print(almost));
      SameValues(Masked(almost, 0xFF));
    }
  }

  /// <summary>
  /// The signed reading of a value a mask keeps below the sign bit is the value (#3648): a bit, (d &gt;&gt; s) &amp; 1, as
  /// lzma's decoder takes it, and 2^31 - 1 on, 2^31 just past the bound; 16 bits as well, and a sign that is no power of two stays.
  /// </summary>
  [Test]
  public void TheSignedReadingOfAMaskedValue_InRange_IsTheValue() {
    PyExpression Reading(PyExpression value, BigInteger sign) => new PyBinary(new PyBinary(value, "^", N(sign)), "-", N(sign));
    var bit = Signed(Masked(new PyBinary(X, ">>", N(3)), 1));
    Assert.That(Run(bit), Is.EqualTo(("(x >> 3) & 1", new List<string> { "2 masked expressions" })));
    SameValues(bit);
    foreach (var (value, expected) in new (PyExpression, string)[] {
      (Reading(Masked(X, 0x7FFFFFFF), 0x80000000), "x & 2147483647"),
      (Reading(Masked(Masked(X, 1), 0xFFFFFFFF), 0x80000000), "x & 1"),
      (Reading(Masked(X, 0x7FFF), 0x8000), "x & 32767"),
      (Reading(Masked(X, 0), 0x80000000), "x & 0")
    }) {
      Assert.That(Run(value).Text, Is.EqualTo(expected));
      SameValues(value);
    }

    foreach (var stays in new[] { Reading(Masked(X, 0x80000000), 0x80000000), Reading(Masked(X, 2), 3), Reading(new PyBinary(X, "|", N(1)), 0x80000000), Reading(Masked(X, 1), 0) }) {
      Assert.That(Run(stays).Text, Does.Contain(" - "), PythonPrinter.Print(stays));
      SameValues(stays);
    }
  }

  [Test]
  public void ANegativeMask_OrAnotherOperand_IsLeftAlone() {
    Assert.That(Run(Masked(Signed(X), -8)).Applied, Is.Empty);
    Assert.That(Run(new PyBinary(Signed(X), "&", Y)).Applied, Is.Empty);
    Assert.That(Run(new PyBinary(Signed(X), "|", N(255))).Applied, Is.Empty);
    Assert.That(Run(new PyCall(new PyName("f"), [Masked(Signed(X), 255)])).Text, Is.EqualTo("f(x & 255)"));
    var pass = new PythonMaskSimplification();
    Assert.That((pass.Id, pass.Name), Is.EqualTo(("O0502", "mask simplification")));
    Assert.That(() => pass.Run(null!, PythonProfile.Default, _ => { }), Throws.ArgumentNullException);
    Assert.That(() => pass.Run(new PyModule([], []), PythonProfile.Default, null!), Throws.ArgumentNullException);
    Assert.That(PythonTargetPasses.Pipeline.Passes.Select(each => each.Id), Is.EqualTo(new[] { "O0502", "O0501" }));
  }

}
