using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Verification.Images;
using Polypiler.Core.Verification.Runners;

namespace Polypiler.Tests.Verification.Runners;

/// <summary>
/// The declarations of an export as <c>tsc</c> emits them, the derivation table of #747 on them, and
/// the check of a supplied signature against them, all without a compiler.
/// </summary>
[TestFixture]
public sealed class TypeScriptSignaturesTests {

  private static TypeScriptDeclaration One(string declarations, string export = "f") => TypeScriptSignatures.Read(declarations, export).Single();

  private static string Derived(string declarations, string export = "f") => TypeScriptSignatures.Derive(TypeScriptSignatures.Read(declarations, export), export).ToString();

  private static CallSignature Signature(string parameters, string? result) => new(
    parameters.Length == 0 ? [] : [.. parameters.Split(';').Select((type, index) => {
      var mode = type.EndsWith(" inout", StringComparison.Ordinal) ? ParameterMode.InOut : type.EndsWith(" out", StringComparison.Ordinal) ? ParameterMode.Out : ParameterMode.In;
      return new CallParameter("p" + index, ImageType.Parse(type.Split(' ')[0]), mode);
    })],
    result is null ? null : ImageType.Parse(result));

  private static string? Incompatibility(string declarations, string parameters, string? result, string export = "f")
    => TypeScriptSignatures.Incompatibility(Signature(parameters, result), TypeScriptSignatures.Read(declarations, export), export);

  [TestCase("export declare function f(a: number): number;", "(a: f64 in) -> f64")]
  [TestCase("export declare function f(a: bigint, b: boolean, c: string): void;", "(a: bigint in, b: bool in, c: utf16 in) -> void")]
  [TestCase("export declare function f(a: Uint8Array): Uint8Array<ArrayBuffer>;", "(a: bytes in) -> bytes")]
  [TestCase("export declare function f(a: Int8Array, b: Uint8ClampedArray, c: Int16Array, d: Uint16Array): void;", "(a: seq<i8> in, b: seq<u8> in, c: seq<i16> in, d: seq<u16> in) -> void")]
  [TestCase("export declare function f(a: Int32Array, b: Uint32Array, c: Float32Array, d: Float64Array): void;", "(a: seq<i32> in, b: seq<u32> in, c: seq<f32> in, d: seq<f64> in) -> void")]
  [TestCase("export declare function f(a: BigInt64Array, b: BigUint64Array): undefined;", "(a: seq<i64> in, b: seq<u64> in) -> void")]
  [TestCase("export declare function f(a: number[], b: readonly bigint[], c: Array<string>, d: ReadonlyArray<boolean>): void;", "(a: seq<f64> in, b: seq<bigint> in, c: seq<utf16> in, d: seq<bool> in) -> void")]
  [TestCase("export declare function f(a: number | undefined, b: null | string, c?: number, d?: number | undefined): void;", "(a: opt<f64> in, b: opt<utf16> in, c: opt<f64> in, d: opt<f64> in) -> void")]
  [TestCase("export declare function f(a: [number, boolean], b: [x: string, y?: number]): [bigint, bigint];", "(a: tuple<f64,bool> in, b: tuple<utf16,opt<f64>> in) -> tuple<bigint,bigint>")]
  [TestCase("export declare function f(a: { x: number; y?: string; 'z': boolean }): (number | null);", "(a: record{x:f64,y:opt<utf16>,z:bool} in) -> opt<f64>")]
  [TestCase("interface P { x: number, readonly y: number }\nexport declare function f(p: P): P;", "(p: record{x:f64,y:f64} in) -> record{x:f64,y:f64}")]
  [TestCase("export type Q = { a: bigint };\ntype R = Q;\nexport declare function f(q: R): void;", "(q: record{a:bigint} in) -> void")]
  [TestCase("export declare const f: (a: number, b?: string) => number;", "(a: f64 in, b: opt<utf16> in) -> f64")]
  [TestCase("declare function g(this: Window, a: number): number;\nexport { g as f };", "(a: f64 in) -> f64")]
  [TestCase("// comment\n/* block */ export declare function f({ a }: { a: number }): number;", "(p0: record{a:f64} in) -> f64")]
  [TestCase("export declare function f(a: number[][]): void;", "(a: seq<seq<f64>> in) -> void")]
  public void EveryRowOfTheTable_IsDerived(string declarations, string signature)
    => Assert.That(Derived(declarations), Is.EqualTo(signature));

  [TestCase("export declare function f(a: any): void;", "the type any of the parameter 'a' of 'f' has no image")]
  [TestCase("export declare function f(): Promise<number>;", "the type Promise<number> of the result of 'f' has no image")]
  [TestCase("export declare function f(a: () => void): void;", "the type () => void of the parameter 'a' of 'f' has no image")]
  [TestCase("export declare function f(...a: number[]): void;", "the rest parameter 'a' of 'f' has no image")]
  [TestCase("export declare function f<T>(a: T): T;", "the export 'f' is generic")]
  [TestCase("export declare function f(a: number): number;\nexport declare function f(a: string): string;", "the export 'f' is overloaded (2 signatures)")]
  [TestCase("declare function f(a: number): number;", "the export 'f' does not exist or is not a function")]
  [TestCase("export declare const f: number;", "the export 'f' does not exist or is not a function")]
  [TestCase("export default function f(a: number): number;", "the export 'f' does not exist or is not a function")]
  public void ADeclarationWithoutARow_IsRefused(string declarations, string message)
    => Assert.That(Assert.Throws<TypeScriptSignatureException>(() => Derived(declarations))!.Message, Does.StartWith(message));

  [TestCase("any")]
  [TestCase("unknown")]
  [TestCase("never")]
  [TestCase("object")]
  [TestCase("symbol")]
  [TestCase("void")]
  [TestCase("Float16Array")]
  [TestCase("[]")]
  [TestCase("[number, any]")]
  [TestCase("[number]")]
  [TestCase("{}")]
  [TestCase("{ a: number; m(): void }")]
  [TestCase("{ [key: string]: number }")]
  [TestCase("{ (x: number): number }")]
  [TestCase("{ new (): object }")]
  [TestCase("{ <T>(x: T): T }")]
  [TestCase("number | string")]
  [TestCase("null | undefined")]
  [TestCase("A & B")]
  [TestCase("'a'")]
  [TestCase("1")]
  [TestCase("-1")]
  [TestCase("true")]
  [TestCase("false")]
  [TestCase("unique symbol")]
  [TestCase("infer X")]
  [TestCase("undefined")]
  [TestCase("null")]
  [TestCase("`x${string}`")]
  [TestCase("typeof x")]
  [TestCase("keyof P")]
  [TestCase("P[number]")]
  [TestCase("NS.Thing")]
  [TestCase("Map<string, number>")]
  [TestCase("new () => object")]
  [TestCase("<T>(x: T) => T")]
  [TestCase("any[]")]
  public void ATypeOutsideTheTable_HasNoImage(string type)
    => Assert.That(TypeScriptSignatures.ImageOf(One($"export declare function f(a: {type}): void;").Parameters[0].Type), Is.Null);

  [Test]
  public void TheTypesSpellThemselves() {
    var declaration = One("export declare function f(a: (number | string)[], b: { x?: number; }, c: [bigint], d: (x: number) => void, ...e: number[]): number | undefined;");

    Assert.That(declaration.ToString(), Is.EqualTo("f((number | string)[], b: { x?: number; }, c: [bigint], d: (x: number) => void, ...e: number[]): number | undefined".Insert(2, "a: ")));
    Assert.That(One("export declare function f<T>(a?: T): T;").ToString(), Is.EqualTo("f<…>(a?: T): T"));
    Assert.That(One("export declare function f(a: ((x: number) => void)[]): void;").Parameters[0].Type.ToString(), Is.EqualTo("((x: number) => void)[]"));
  }

  [Test]
  public void StatementsTheSignatureDoesNotNeed_AreSkipped() {
    const string declarations = """
      import { X } from './x.js';
      declare namespace N {
        function f(a: string): string;
      }
      declare enum E { A = 1, B }
      export declare class C { m(): void; }
      type Generic<T> = { value: T };
      type Loop = Loop[];
      interface Base<T> extends Other<T>, More { v: T }
      export declare let f: (a: number) => number;
      export declare var g: (a: number) => number;
      export declare const notAFunction: string;
      export { E, C as D } from './y.js';
      export {};
      """;

    Assert.That(Derived(declarations), Is.EqualTo("(a: f64 in) -> f64"));
    Assert.That(TypeScriptSignatures.ImageOf(One("type Loop = Loop[];\nexport declare function f(a: Loop): void;").Parameters[0].Type), Is.Null);
    Assert.That(TypeScriptSignatures.ImageOf(One("type G<T> = T;\nexport declare function f(a: G<number>): void;").Parameters[0].Type), Is.Null);
    Assert.That(One("export declare function f(a, b: number): void;").Parameters[0].Type.ToString(), Is.EqualTo("any"));
    Assert.That(One("export declare function f(a: number);").Result.ToString(), Is.EqualTo("any"));
    Assert.That(One("export declare function f(a: number): void; export declare function g").Parameters, Has.Count.EqualTo(1));
    Assert.That(TypeScriptSignatures.Read("export declare function f(", "f").Single().Parameters, Is.Empty);
    Assert.That(TypeScriptSignatures.Read("export declare function f(a: 'unterminated", "f").Single().Parameters, Has.Count.EqualTo(1));
    Assert.That(TypeScriptSignatures.Read("/* unterminated", "f"), Is.Empty);
    Assert.That(TypeScriptSignatures.Read("declare namespace N { const x = { a: 1 }", "f"), Is.Empty);
    Assert.That(TypeScriptSignatures.Read("export declare function f(a: { m(): void", "f").Single().Parameters, Has.Count.EqualTo(1));
    Assert.That(TypeScriptSignatures.Read("export declare function f(a: { [k: string]: number", "f").Single().Parameters, Has.Count.EqualTo(1));
    Assert.That(TypeScriptSignatures.Read("export declare function f(a: [number", "f").Single().Parameters, Has.Count.EqualTo(1));
    Assert.That(TypeScriptSignatures.Read("export declare function f(a: Map<string", "f").Single().Parameters, Has.Count.EqualTo(1));
    Assert.That(TypeScriptSignatures.Read("export declare function f<T(", "f").Single().Generic, Is.True);
    Assert.That(TypeScriptSignatures.Read("export declare function f({ a: number", "f").Single().Parameters.Single().Name, Is.EqualTo("p0"));
    Assert.That(TypeScriptSignatures.Read("export declare function f(a: P[0]): void;", "f").Single().Parameters[0].Type.ToString(), Is.EqualTo("P[…]"));
    Assert.That(TypeScriptSignatures.Read("export declare function f(a: NS.", "f").Single().Parameters[0].Type.ToString(), Is.EqualTo("NS"));
    Assert.That(TypeScriptSignatures.Read("export declare function f(a: 1.5): void;", "f").Single().Parameters[0].Type.ToString(), Is.EqualTo("1.5"));
    Assert.That(TypeScriptSignatures.Read("export { f", "f"), Is.Empty);
    Assert.That(TypeScriptSignatures.Read("export declare function", "" + "f"), Is.Empty);
    Assert.That(TypeScriptSignatures.Read("declare { }\ninterface X extends Y", "f"), Is.Empty);
    Assert.That(TypeScriptSignatures.Read("export declare const f: (a", "f"), Is.Empty);
    Assert.That(TypeScriptSignatures.Read("export declare const f: (a)", "f"), Is.Empty);
    Assert.That(One("export declare function f(a: { b; [k: string]: number; }): void; // trailing").Parameters[0].Type.Members.Select(member => member.Type.ToString()), Is.EqualTo(new[] { "any", "signature" }));
    Assert.That(One("export declare function f(a_$b: 'it\\'s'): void;").Parameters[0].ToString(), Is.EqualTo("a_$b: 'it\\'s'"));
  }

  [Test]
  public void AnOverload_FitsWhenAnyOfItsDeclarationsDoes() {
    const string overloads = "export declare function f(a: string): string;\nexport declare function f(a: number): number;";

    Assert.That(Incompatibility(overloads, "u32", "u32"), Is.Null);
    Assert.That(Incompatibility(overloads, "bool", "bool"), Is.EqualTo("the signature (p0: bool in) -> bool does not fit the declaration of 'f': parameter 'p0' is bool, declared string"));
  }

  [TestCase("export declare function f(a: number): number;", "u8", "u8", null)]
  [TestCase("export declare function f(a: number): number;", "i32", "f32", null)]
  [TestCase("export declare function f(a: number): number;", "char16", "f64", null)]
  [TestCase("export declare function f(a: number): number;", "enum<u8>", "f64", null)]
  [TestCase("export declare function f(a: number): number;", "i64", "f64", "parameter 'p0' is i64, declared number")]
  [TestCase("export declare function f(a: bigint): bigint;", "i64", "bigint", null)]
  [TestCase("export declare function f(a: bigint): bigint;", "u32", "u64", "parameter 'p0' is u32, declared bigint")]
  [TestCase("export declare function f(a: bigint): bigint;", "utf16", "u64", "parameter 'p0' is utf16, declared bigint")]
  [TestCase("export declare function f(a: string): boolean;", "utf8", "bool", null)]
  [TestCase("export declare function f(a: string): boolean;", "bytes", "bool", "parameter 'p0' is bytes, declared string")]
  [TestCase("export declare function f(a: Uint8Array): Uint8Array;", "seq<u8>", "bytes", null)]
  [TestCase("export declare function f(a: Uint8ClampedArray): void;", "bytes", null, "parameter 'p0' is bytes, declared Uint8ClampedArray")]
  [TestCase("export declare function f(a: Float32Array): void;", "seq<f64>", null, "parameter 'p0' is seq<f64>, declared Float32Array")]
  [TestCase("export declare function f(a: Float16Array): void;", "seq<f32>", null, "parameter 'p0' is seq<f32>, declared Float16Array")]
  [TestCase("export declare function f(a: number[]): void;", "seq<i32> inout", null, null)]
  [TestCase("export declare function f(a: number[]): void;", "bytes", null, "parameter 'p0' is bytes, declared number[]")]
  [TestCase("export declare function f(a: [number, string]): void;", "tuple<u8,utf16>", null, null)]
  [TestCase("export declare function f(a: [number, string]): void;", "tuple<u8,utf16,u8>", null, "parameter 'p0' is tuple<u8,utf16,u8>, declared [number, string]")]
  [TestCase("export declare function f(a: { x: number; y?: string }): void;", "record{y:opt<utf16>,x:u8}", null, null)]
  [TestCase("export declare function f(a: { x: number; y?: string }): void;", "record{x:u8,z:utf16}", null, "parameter 'p0' is record{x:u8,z:utf16}, declared { x: number; y?: string; }")]
  [TestCase("export declare function f(a: { x: number }): void;", "record{x:u8,y:u8}", null, "parameter 'p0' is record{x:u8,y:u8}, declared { x: number; }")]
  [TestCase("export declare function f(a: number | null): void;", "opt<u8>", null, null)]
  [TestCase("export declare function f(a: number | string | null): void;", "opt<union<u8|utf16>>", null, null)]
  [TestCase("export declare function f(a: null | undefined): void;", "opt<u8>", null, null)]
  [TestCase("export declare function f(a: number | string): void;", "union<u8|utf8>", null, null)]
  [TestCase("export declare function f(a: number | string): void;", "union<u8|bool>", null, "parameter 'p0' is union<u8|bool>, declared number | string")]
  [TestCase("export declare function f(a: number | string): void;", "utf16", null, null)]
  [TestCase("export declare function f(a: undefined | number): void;", "union<null|u8>", null, null)]
  [TestCase("export declare function f(a: null | void | number): void;", "union<null|u8>", null, null)]
  [TestCase("export declare function f(a: unknown): void;", "record{q:bool}", null, null)]
  [TestCase("export declare function f(a: 'a'): void;", "utf16", null, "parameter 'p0' is utf16, declared 'a'")]
  [TestCase("export declare function f(a: symbol): void;", "utf16", null, "parameter 'p0' is utf16, declared symbol")]
  [TestCase("export declare function f(a?: number): void;", "", null, null)]
  [TestCase("export declare function f(a?: number): void;", "opt<f64>", null, null)]
  [TestCase("export declare function f(a?: number): void;", "u8", null, null)]
  [TestCase("export declare function f(a: number, b?: number): void;", "", null, "f(a: number, b?: number): void takes 1 to 2 argument(s), the signature 0")]
  [TestCase("export declare function f(a: number): void;", "u8;u8", null, "f(a: number): void takes 1 argument(s), the signature 2")]
  [TestCase("export declare function f(a: number, ...b: string[]): void;", "u8;utf16;utf16", null, null)]
  [TestCase("export declare function f(a: number, ...b: string[]): void;", "", null, "f(a: number, ...b: string[]): void takes at least 1 argument(s), the signature 0")]
  [TestCase("export declare function f(...b: any): void;", "u8", null, null)]
  [TestCase("export declare function f(a: number): void;", "u8 out", null, "parameter 'p0' is out u8, and TypeScript passes no u8 by reference")]
  [TestCase("export declare function f(a: number): void;", "u8 inout", null, "parameter 'p0' is inout u8, and TypeScript passes no u8 by reference")]
  [TestCase("export declare function f(a: Uint8Array): void;", "bytes inout", null, null)]
  [TestCase("export declare function f(a: { x: number }): void;", "record{x:u8} inout", null, null)]
  [TestCase("export declare function f(a: [number, number]): void;", "tuple<u8,u8> inout", null, null)]
  [TestCase("export declare function f(): number;", "", null, "the signature has no result, declared number")]
  [TestCase("export declare function f(): any;", "", null, null)]
  [TestCase("export declare function f(): unknown;", "", null, null)]
  [TestCase("export declare function f(): void;", "", "u8", "the result is u8, declared void")]
  [TestCase("export declare function f(): number;", "", "bool", "the result is bool, declared number")]
  public void ASuppliedSignature_IsCheckedAgainstTheDeclaration(string declarations, string parameters, string? result, string? reason) {
    var signature = Signature(parameters, result);
    var expected = reason is null ? null : $"the signature {signature} does not fit the declaration of 'f': {reason}";

    Assert.That(Incompatibility(declarations, parameters, result), Is.EqualTo(expected));
  }

  [Test]
  public void AnExportThatDoesNotExist_IsIncompatibleWithEverySignature()
    => Assert.That(Incompatibility("export declare function g(): void;", "", null), Is.EqualTo("the export 'f' does not exist or is not a function"));

  [Test]
  public void ThePresentType_DropsNullAndUndefined() {
    var declaration = One("export declare function f(a: number | undefined, b: number | string | null, c: number, d?: string): void;");

    Assert.That(TypeScriptSignatures.Present(declaration.Parameters[0].Type).ToString(), Is.EqualTo("number"));
    Assert.That(TypeScriptSignatures.Present(declaration.Parameters[1].Type).ToString(), Is.EqualTo("number | string"));
    Assert.That(TypeScriptSignatures.Present(declaration.Parameters[2].Type).ToString(), Is.EqualTo("number"));
    Assert.That(TypeScriptSignatures.TypeOf(declaration.Parameters[3]).ToString(), Is.EqualTo("string | undefined"));
    Assert.That(TypeScriptSignatures.TypeOf(declaration.Parameters[2]).ToString(), Is.EqualTo("number"));
    Assert.That(TypeScriptSignatures.TypeOf(new TypeScriptMember("m", declaration.Parameters[0].Type, true)).ToString(), Is.EqualTo("number | undefined | undefined"));
    Assert.That(TypeScriptSignatures.TypeOf(new TypeScriptMember("m", declaration.Parameters[2].Type, false)).ToString(), Is.EqualTo("number"));
  }

  [Test]
  public void TheTypedArrays_AreKnownByName() {
    Assert.That(TypeScriptSignatures.IsTypedArray("BigUint64Array"), Is.True);
    Assert.That(TypeScriptSignatures.IsTypedArray("Array"), Is.False);
  }

  [Test]
  public void NullArguments_AreRefused() {
    var declaration = One("export declare function f(): void;");
    var signature = Signature("", null);
    IReadOnlyList<TypeScriptDeclaration> declarations = [declaration];

    Assert.Throws<ArgumentNullException>(() => TypeScriptSignatures.Read(null!, "f"));
    Assert.Throws<ArgumentException>(() => TypeScriptSignatures.Read("", " "));
    Assert.Throws<ArgumentNullException>(() => TypeScriptSignatures.Derive(null!, "f"));
    Assert.Throws<ArgumentNullException>(() => TypeScriptSignatures.Derive(declarations, null!));
    Assert.Throws<ArgumentNullException>(() => TypeScriptSignatures.ImageOf(null!));
    Assert.Throws<ArgumentNullException>(() => TypeScriptSignatures.Incompatibility(null!, declarations, "f"));
    Assert.Throws<ArgumentNullException>(() => TypeScriptSignatures.Incompatibility(signature, null!, "f"));
    Assert.Throws<ArgumentNullException>(() => TypeScriptSignatures.Incompatibility(signature, declarations, null!));
    Assert.Throws<ArgumentNullException>(() => TypeScriptSignatures.Fits(null!, declaration.Result));
    Assert.Throws<ArgumentNullException>(() => TypeScriptSignatures.Fits(ImageType.U8, null!));
    Assert.Throws<ArgumentNullException>(() => TypeScriptSignatures.Present(null!));
    Assert.Throws<ArgumentNullException>(() => TypeScriptSignatures.TypeOf((TypeScriptParameter)null!));
    Assert.Throws<ArgumentNullException>(() => TypeScriptSignatures.TypeOf((TypeScriptMember)null!));
  }

}
