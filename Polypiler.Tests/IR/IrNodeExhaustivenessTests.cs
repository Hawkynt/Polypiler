using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.IR;

/// <summary>
/// #1993: every switch over the nodes of the IR in its core - the parts of a tree, the verifier, the
/// format of a module in bytes - names each kind of node, and a kind added without an arm fails here,
/// named, rather than passing as a leaf. Every concrete kind is found by reflection and built with the
/// least its constructor takes, with its optional parts both missing and given.
/// </summary>
[TestFixture]
public sealed class IrNodeExhaustivenessTests {

  private static readonly IrLocal _local = new("x", IrType.I32);

  private static IEnumerable<Type> Kinds() => typeof(IrExpr).Assembly.GetTypes()
    .Where(type => !type.IsAbstract && (typeof(IrExpr).IsAssignableFrom(type) || typeof(IrStmt).IsAssignableFrom(type)))
    .OrderBy(type => type.Name, StringComparer.Ordinal);

  /// <summary>A value of a constructor's parameter: the least of its type, or, where <paramref name="given"/>, something for an optional one.</summary>
  private static object? Value(ParameterInfo parameter, bool given) {
    var type = parameter.ParameterType;
    var optional = new NullabilityInfoContext().Create(parameter).WriteState == NullabilityState.Nullable;
    if (optional && !given && !type.IsValueType)
      return null;
    if (Nullable.GetUnderlyingType(type) is { } underlying)
      type = underlying;
    return Of(type);
  }

  private static object Of(Type type) {
    if (type == typeof(IrType))
      return IrType.I32;
    if (type == typeof(IrExpr))
      return new IrConst(IrType.I32, 0);
    if (type == typeof(IrStmt))
      return new IrBlock([]);
    if (type == typeof(IrBlock))
      return new IrBlock([]);
    if (type == typeof(IrLocal))
      return _local;
    if (type == typeof(string))
      return "x";
    if (type == typeof(bool))
      return false;
    // An optional holds at least one missing value (#2029): None is no set of them.
    if (type == typeof(IrMissing))
      return IrMissing.Null;
    if (type.IsEnum)
      return Enum.GetValues(type).GetValue(0)!;
    if (type.IsPrimitive)
      return Convert.ChangeType(0, type, System.Globalization.CultureInfo.InvariantCulture);
    if (type == typeof(System.Numerics.BigInteger))
      return System.Numerics.BigInteger.Zero;
    if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
      return Array.CreateInstance(type.GetGenericArguments()[0], 0);
    if (type == typeof(IrGlobal))
      return new IrGlobal("g", IrType.I32, null);
    if (type == typeof(IrMethod))
      return new IrMethod("M", "M", false);
    if (type == typeof(IrField))
      return new IrField("f", IrType.I32, false);
    if (type == typeof(IrClassType))
      return IrExceptionClass.Exception;
    if (type == typeof(IrConstructor))
      return IrExceptionClass.Constructor(IrExceptionClass.Exception, 0);
    if (type == typeof(IrModuleConst))
      return new IrModuleConst("c", IrType.I32, [0]);
    if (type == typeof(IrLambda))
      return IrLambda.Of([], IrType.Void, [], new IrBlock([]));
    throw new AssertionException($"No value of the type {type.Name} is known to the test; add one.");
  }

  private static IEnumerable<TestCaseData> Nodes() {
    foreach (var kind in Kinds()) {
      var constructor = kind.GetConstructors().OrderByDescending(candidate => candidate.GetParameters().Length).First();
      foreach (var given in new[] { false, true }) {
        object node;
        try {
          node = constructor.Invoke([.. constructor.GetParameters().Select(parameter => Value(parameter, given))]);
        } catch (TargetInvocationException) when (!given) {
          // A constructor that rejects a missing optional part has no such node.
          continue;
        }
        yield return new TestCaseData(node).SetName($"{kind.Name} ({(given ? "every part given" : "optional parts missing")})");
      }
    }
  }

  [Test]
  public void TheKinds_AreFound() {
    var names = Kinds().Select(kind => kind.Name).ToList();
    Assert.That(names, Is.SupersetOf(new[] { "IrConst", "IrBinary", "IrVariantOf", "IrUnionValue", "IrHost", "IrSequence", "IrBlock", "IrForEachSequence", "IrYieldBreak" }));
    Assert.That(names, Has.Count.GreaterThanOrEqualTo(80));
  }

  [TestCaseSource(nameof(Nodes))]
  public void EveryKind_PassesThroughEveryCoreSwitch(object node) {
    if (node is IrExpr expression) {
      var operands = IrTree.Operands(expression);
      var rebuilt = IrTree.With(expression, operands);
      Assert.That(rebuilt.GetType(), Is.EqualTo(expression.GetType()));
      Assert.That(IrTree.Operands(rebuilt), Is.EqualTo(operands), "rebuilt from its own operands");
      Check(new IrExprStmt(expression));
      return;
    }

    var statement = (IrStmt)node;
    var blocks = IrTree.Blocks(statement);
    var expressions = IrTree.Expressions(statement);
    if (statement is not IrBlock) {
      var rebuilt = IrTree.With(statement, expressions, blocks);
      Assert.That(rebuilt.GetType(), Is.EqualTo(statement.GetType()));
      Assert.That(IrTree.Expressions(rebuilt), Is.EqualTo(expressions), "rebuilt from its own parts");
      Assert.That(IrTree.Blocks(rebuilt), Is.EqualTo(blocks));
    }
    Check(statement);
  }

  /// <summary>The verifier and the format of a module in bytes over a function that holds the statement: neither meets a kind it has no arm for.</summary>
  private static void Check(IrStmt statement) {
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Void, [], [_local], new IrBlock([statement]))]);
    Assert.That(() => IrVerifier.Verify(module), Throws.Nothing);
    byte[] bytes;
    try {
      bytes = IrModuleFormat.Write(module);
    } catch (ArgumentException) {
      // A part the module does not own, such as a method of no class of it, has no form in its bytes;
      // the kind of the node was known.
      return;
    }

    Assert.That(IrModuleFormat.Write(IrModuleFormat.Read(bytes)), Is.EqualTo(bytes), "the bytes read back write the same bytes");
  }

  private sealed record Unarmed() : IrExpr(IrType.I32);

  private sealed record UnarmedStatement : IrStmt;

  [Test]
  public void AKindWithoutAnArm_IsNamed_WhereverItIsMet() {
    var expression = new Unarmed();
    var statement = new UnarmedStatement();
    Assert.That(() => IrTree.Operands(expression), Throws.TypeOf<UnreachableException>().With.Message.Contains("Unarmed"));
    Assert.That(() => IrTree.With(expression, []), Throws.TypeOf<UnreachableException>().With.Message.Contains("Unarmed"));
    Assert.That(() => IrTree.Expressions(statement), Throws.TypeOf<UnreachableException>().With.Message.Contains("UnarmedStatement"));
    Assert.That(() => IrTree.Blocks(statement), Throws.TypeOf<UnreachableException>().With.Message.Contains("UnarmedStatement"));
    Assert.That(() => IrTree.With(statement, [], []), Throws.TypeOf<UnreachableException>().With.Message.Contains("UnarmedStatement"));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Void, [], [], new IrBlock([new IrExprStmt(expression), statement]))]);
    Assert.That(() => IrVerifier.Verify(module), Throws.TypeOf<UnreachableException>().With.Message.Contains("Unarmed"));
    Assert.That(() => IrModuleFormat.Write(module), Throws.TypeOf<UnreachableException>().With.Message.Contains("Unarmed"));
    Assert.That(() => IrModuleFormat.Write(module with { Functions = [new IrFunction("F", true, IrType.Void, [], [], new IrBlock([statement]))] }),
      Throws.TypeOf<UnreachableException>().With.Message.Contains("UnarmedStatement"));
  }

}
