using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript.Syntax;
using Polypiler.Core.Syntax;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// The owned parser against Acornima itself (#1679), on the forms no fixture and no probe holds: every
/// operator, every escape of a template, every form of a declaration, a class member, an import and an
/// export, the boundaries of the number forms, and the refusals beside them.
/// </summary>
[TestFixture]
public static class JsOwnedParserOracleTests {

  private static readonly string[] BinaryOperators = [
    "||", "&&", "??", "|", "^", "&", "==", "!=", "===", "!==", "<", "<=", ">", ">=", "in", "instanceof",
    "<<", ">>", ">>>", "+", "-", "*", "/", "%", "**"
  ];

  private static readonly string[] UnaryOperators = ["!", "~", "+", "-", "typeof", "void", "delete"];

  private static readonly string[] AssignmentOperators = [
    "=", "??=", "||=", "&&=", "|=", "^=", "&=", "<<=", ">>=", ">>>=", "+=", "-=", "*=", "/=", "%=", "**="
  ];

  private static readonly string[] Expressions = [
    // literals and the boundaries of their forms
    "0", "00", "010", "08", "0x0", "0XfF", "0B11", "0O17", "0xFFFFFFFFFFFFFFFF", "0x10000000000000000", "1e3", "1E-3", "0.5e+2",
    "9007199254740993", "0n", "1_000n", "0b11n", "0o17n", "/a[/\\]]\\/b/gimsuy", "/x/", "true", "false", "null", "this",
    "\"\\x41\\u0042\\u{43}\"", "'a\\\nb'",
    // template escapes, valid and in a tagged template also invalid
    "`\\n\\r\\t\\b\\f\\v\\\\\\`\\$`", "`a\\\nb`", "`\\x4a\\x4A\\u004b\\u{4C}\\u{1F600}`", "`\\0`", "`a\nb`", "``", "`${a}`", "`${a}${b}`",
    "t`\\xZZ`", "t`\\u{110000}`", "t`\\u{zz}`", "t`\\uZZZZ`", "t`a${b}c`", "t.u`x`", "t`a``b`", "t`\\1\\8`", "`a\r\nb`", "`a\\\r\nb`", "`a\rb`", "`a\r\n${b}\r\n`",
    // lists with holes and trailing commas
    "[]", "[,]", "[1,,2]", "[,,1,]", "[1,]", "[...a, ...b]", "f(1,)", "f(...a, b)", "{}",
    // members, calls and new
    "a.b.c", "a[b][c]", "a?.b", "a?.[b]", "a?.(b)", "a?.b.c(d)[e]", "(a?.b).c", "a.if", "new A", "new A()", "new A(1, 2)", "new a.b.C(d)",
    "new a[b](c)", "new a[b].c", "new A().b", "new (f())()", "new new A()()", "new A(...b)", "import('x')", "import('x').then(f)",
    // functions and arrows
    "function () {}", "function f(a, b = 1, ...c) {}", "function* () { yield; yield a; yield* b; }", "async function () { await a; }",
    "async function* f() { yield await a; }", "async function n() {}", "a => a", "() => {}", "(a, b) => a + b", "(a, b,) => a",
    "({ a, b: c = 1, ...d }) => a", "([a, , b = 1, ...c]) => a", "(...a) => a", "(a = 1) => ({})", "async a => a", "async () => {}",
    "async (a, b) => await a", "a => b => c", "async(a, b)", "async", "function () { return new.target; }",
    // classes
    "class {}", "class A {}", "class extends B {}", "class A extends (B, C) {}", "class { ; }", "function ({ a: b = 1, [c]: d = 2 }) {}", "({ a: b = 1 }) => function ({ a: b = 1 }) {}", "(a, { b: { c: d = 1 } }) => a", "async (...a, b)", "([...a, b])", "async ({ a: b = 1 }) => a",
    // the conditional, sequences and precedence
    "a ? b : c", "a ? b : c ? d : e", "a ? b ? c : d : e", "a ? b = 1 : c = 2", "a ? x => x : y", "(a, b, c)", "(a ?? b) || c", "a || (b ?? c)",
    "a + b * c - d", "a ** b ** c", "(-a) ** b", "a ** -b", "a ** -b ** c", "a ** !b", "++a", "--a.b", "a++", "a[b]--", "- -a", "typeof typeof a", "((a))", "((a)) + ((b))",
    // objects
    "({ a: 1, 'b': 2, 3: 4, [c]: 5, 6n: 7 })", "({ a, b, })", "({ get a() { return 1; }, set a(v) {} })", "({ get: 1, set: 2, async: 3 })",
    "({ get, set, async })", "({ get() {}, set() {}, async() {} })", "({ get 'a'() {}, set 1(v) {}, get [b]() {} })",
    "({ async a() {}, *b() {}, async *c() {}, async [d]() {}, *[e]() {}, async 'f'() {} })", "({ ...a, b })", "({ if: 1, class: 2 })", "({ __proto__: null })",
    // destructuring assignments
    "[a, b] = c", "[a, , ...b] = c", "({ a, b: c } = d)", "({ a = 1 } = b)", "[a = 1, [b], { c }] = d", "({ a: b.c, ...d.e } = f)", "({ a: [b, { c = 1 }], [d]: e = 2 } = f)", "[(a), (b.c)] = d", "a = [b] = c", "[...a.b] = c", "[...[a]] = b",
    // in, yield and await where a head, a bracket or a function around them opens or closes them
    "a ? b in c : d", "a ? (b, c) : d", "function () { yield(1); }", "function* () { yield* yield a; }",
    "function* () { return function () { yield(1); }; }", "async function () { return function () { await(1); }; }", "async function () { return () => { await(1); }; }",
    "class extends f(a) {}", "class extends a.b {}", "`a${ { b: 1 }.b }c`"
  ];

  private static readonly string[] Statements = [
    "", "// c", "/* c */", "#!/usr/bin/env node\na", ";", ";;", "{}", "{ a; b }", "'use strict'; a", "\"use strict\"\nfunction f() {}",
    // declarations
    "var a", "var a, b = 1", "let a = 1, b", "const a = 1", "let [a, b = 2, ...c] = d", "let [, a] = b", "const { a, b: c, d = 1, e: f = 2, ...g } = h",
    "const { 'a': b, 1: c, [d]: e } = f", "const { a: { b }, c: [d] } = e", "const {} = a", "const [] = a", "let\na", "var let_ = 1", "let a = 1\nlet b = a + 1",
    // control flow
    "if (a) b", "if (a) b; else c", "if (a) {} else if (b) {} else {}", "while (a) b", "while (a) { break; continue }", "do a; while (b)", "do {} while (a) b",
    "for (;;) {}", "for (a; b; c) d", "for (var i = 0; i < 1; ++i) {}", "for (let i = 0, j = 1; ; ) {}", "for (const a of b) {}", "for (let a in b) {}",
    "for (var a in b) {}", "for (a in b) c", "for (a of b) c", "for (a.b of c) d", "for ([a, b] of c) d", "for (const [a, b] of c) {}", "for (const { a } of c) {}",
    "for (var i = (a in b); ; ) {}", "for (let i = 0; i < 1; i++, j--) {}", "async function f() { for await (const a of b) {} }",
    "a: for (;;) { break a }", "a: for (;;) { continue a; }", "a: b: c", "a: { break a; }",
    "switch (a) {}", "switch (a) { case 1: }", "switch (a) { case 1: case 2: b; break; default: c }", "switch (a) { default: case 1: b }",
    "while (a) {} b", "while (a) ;", "while (a) {};", "with (a) {} b", "for (i = 0, j = 1; ; ) {}", "for (var i = function () { a in b; }; ; ) {}",
    "for (var i = f(a in b)[c in d], e = [f in g]; ; ) {}", "for (var i = { a: b in c }; ; ) {}", "for (var i = a ? b in c : d; ; ) {}", "for ({ a, b } of c) d", "for ([a = 1] in b) c",
    "for (const a of b, c) {}", "do a; while (b) c", "async function f() { try { await a } catch (b) { await b } finally { await c } }", "function* f() { try {} catch (a) { yield a } }",
    "function f() { try {} catch (a) { return a } }", "async function\nf() {}", "async function* f() { yield\na }", "a: function f() {}",
    "try {} catch {}", "try {} catch (a) {}", "try {} catch ({ a, b }) {}", "try {} catch ([a]) {}", "try {} finally {}", "try {} catch (a) {} finally {}",
    "throw a", "throw new Error('x');", "debugger", "debugger;", "with (a) b", "with (a) {}", "function f() { return }", "function f() { return\na }", "function f() { return a, b }",
    // functions, whose strictness runs into the ones inside
    "function f() { 'use strict'; function g() {} }", "function* f() { yield\na }", "function* f() { const a = yield; b(yield, yield c); [yield]; }",
    "function* f() { yield a ? b : c }", "async function f() { await a; await (b, c) }", "async function* f() { yield* a }", "function f({ a }, [b], ...[c]) {}",
    "function f() {}\n(a)", "a\n++b", "a\n(b)", "a = b\n/c/d", "async\nfunction f() {}", "x = async\nfunction f() {}", "async () => {}\na", "x = a =>\nb", "x = (a, b) =>\n{}", "x = async a =>\nb", "x = async () =>\nb",
    "'function'", "'if' + 'this'", "x = 'true'", "x = ['null', 'false', 'super', 'new', 'class']", "f('async', 'yield', 'await')", "({ 'get': 1, 'async'() {} })", "class A { 'static'() {} 'constructor'() {} }",
    "class A { #a; b() { return this.#a / 2 / c; } }", "x = a.if / b / c", "x = a?.in / b / c", "x = a.return\n/b/c", "x = {}\n/a/g", "x = `${a}` / b / c",
    "x = [...(a), ...(b, c)]", "x = { ...(a), b: (c), d: ((e)) }", "f(...(a))", "(a), (b)", "x = ((a), (b))", "x = ((a) ? (b) : (c))", "x = (a)\n", "return_: (a)", "x = (a).b", "x = (a)(b)", "x = (a) + (b)", "(a) => (b)", "x = -(a)",
    "for (a of (b)) c", "class A { a = (b) }", "x = (a) = (b)", "[(a)] = b", "({ a: (b) } = c)", "x = new (a)", "x = (a)++", "x = `${(a)}`", "let a = (b), c = (d)", "x = (yield_)", "function f(a = (b), c) {}", "let { a = (b), c: d = (e) } = f", "[a = (b)] = c", "({ a = (b), c: d = (e) } = f)", "({ a = (b) }) => a",
    "class A { static constructor() {} ['constructor']() {} }",
    // class members
    "class A { constructor() {} }", "class A extends B { constructor(a) { super(a); super.b(); } }", "class A { a; b = 1; 'c' = 2; 3 = 4; [d] = 5; #e; #f = 6; }",
    "class A { static a; static b = 1; static #c = 2; static [d] = 3; }", "class A { static { a; } static {} }",
    "class A { get a() { return 1; } set a(v) {} static get b() { return 1; } static set b(v) {} }", "class A { get #a() { return 1; } set #a(v) {} b() { return this.#a; } }",
    "class A { a() {} *b() {} async c() {} async *d() {} static e() {} static async f() {} static *g() {} static async *h() {} }",
    "class A { get() {} set() {} async() {} static() {} }", "class A { get; set; async; static }", "class A { get = 1; set = 2; async = 3; static = 4 }",
    "class A { 'a'() {} 1() {} [b]() {} #c() {} }", "class A { a\nb\nc = 1\n}", "class A { #a; has(b) { return #a in b; } }", "class A { a = () => this; b = function () {}; }",
    // modules
    "import 'a'", "import a from 'a'", "import * as a from 'a'", "import { a } from 'a'", "import { a as b, c, } from 'a'", "import { 'a-b' as c } from 'a'", "import {} from 'a'",
    "import a, { b } from 'a'", "import a, * as b from 'a'", "import { default as a } from 'a'", "import.meta.url", "await a; export {}",
    "export {}", "const a = 1; export { a }", "const a = 1, b = 2; export { a as b, b as 'c-d', }", "export { a, b as c } from 'a'", "export { default } from 'a'", "export { 'a-b' } from 'a'", "export * from 'a'",
    "export * as a from 'a'", "export * as 'a-b' from 'a'", "export var a = 1", "export let a, b", "export const { a, b: [c] } = d", "export function f() {}", "export function* f() {}",
    "export async function f() {}", "export async function* f() {}", "export class A {}", "export class A extends B {}", "export default a", "export default { a: 1 }", "export default [a]",
    "export default function () {}", "export default function f() {}", "export default function* () {}", "export default function* f() {}", "export default async function () {}",
    "export default async function f() {}", "export default async function* () {}", "export default async () => {}", "export default class {}", "export default class A {}",
    "export default class extends A {}", "export default (a, b)", "export { f }; function f() {}", "export { A }; class A {}", "export { a }; import a from 'a'",
    "export { a }; import { b as a } from 'a'", "export { a }; import * as a from 'a'", "export { a, b, c, d }; const { a, x: b = 1, ...c } = e, [, d] = f", "export { a, b }; const [a = 1, ...b] = c",
    "export { f }; export function f() {}", "export { a as b, c as d }; export const a = 1, c = 2;", "export { a as b }; export const { c: a } = d", "export { A as B }; export class A {}", "export { a as b, a as c }; var a",
    "export { f }; export default function f() {}"
  ];

  private static readonly string[] Refusals = [
    "var", "var 1", "let a b", "const a = ", "a b", "a +", "(a", "[a", "{ a", "f(a", "f(a b)", "a.", "a.1", "a?.", "if a", "if (a", "while ()", "do a", "for (", "for (a", "for (;)",
    "for (var a of b", "switch (a) { b }", "try {}", "try a", "catch {}", "throw", "throw\na", "new", "class", "class {}", "class A {", "class A { a b }", "function", "function f", "function f(", "function f() {",
    "function () {}", "-a ** b", "a ?? b || c", "a || b ?? c", "a && b ?? c", "a?.b = 1", "a?.[b] = 1", "a?.b() = 1", "a?.b.c = 1", "'use strict'; 010", "export { a }", "export { a } from b", "export a",
    "export default", "import a", "import { a } from b", "import { a b } from 'a'", "=> a", "a => ", ")", "]", "}", "'use strict'; with (a) b", "function f() { 'use strict'; with (a) b }", "else", "/a", "'a", "\"a\nb\"", "`a", "`${a", "/* a", "1a", "0x", "0b2", "0b12", "0o8", "0xG", "0b", "0o", "0x_1", "0x1_", "1_", "1__0", "0x1__0", "1._0", "1.0_", "1e", "1e+", "1e_1", "1e1_", "1_e1", "0_1", "1.5n", "1e3n", "010n", "08n", "07.5", "0x1g", "3in []", "0xn",
    "#a", "@", "x = #a", "#!/bin/a", "#", "`${a b}`", "`${}`", "`${a`", "`\\u{zz}`", "`\\u{110000}`", "`\\uZZZZ`", "`\\xZ1`", "`a${b}\\xZ1`",
    "f(,)", "f(a,, b)", "function f(,) {}", "function f(a,, b) {}", "function f(...a, b) {}", "function f(...a,) {}", "(,) => a", "({,})", "({ a,, b })", "({ a b })", "[a b]",
    "const { a b } = c", "const { a,, b } = c", "const [a b] = c", "const [...a, b] = c", "const { ...a, b } = c", "import { , } from 'a'", "import { a,, b } from 'a'", "export { , }", "const a = 1; export { a a }",
    "function () {} a", "function* () {}", "async function () {}", "if (a) function () {}", "export { a as b }; export { c as b }; var a, c", "export default a; export default b",
    "export * as a from 'a'; export * as a from 'b'", "export { a, b as c }; export const a = 1, b = 2;", "1 = a", "f() = a", "a + b = c", "[a] += b", "({ a }) = b", "([a]) = b",
    "(a = 1) = 2", "[a + b] = c", "({ a: 1 } = b)", "({ a() {} } = b)", "({ get a() {} } = b)", "[...a, b] = c", "[...a,] = c", "[...a = 1] = c", "[([a])] = b", "[(a = 1)] = 2", "({ a: ({ b }) } = c)", "({ ...{ a } } = c)",
    "({ ...({ a }) } = c)", "({ ...a, b } = c)", "x = { a = 1 }", "f({ a = 1 })", "({ a: { b = 1 } })", "({ a = 1 }).b", "1++", "++1", "f()--", "a?.b++", "--a?.b", "for (1 of a) b", "for (f() in a) b", "for (a + b of c) d",
    "for (a?.b of c) d", "for (({ a }) of c) d", "a?.b += 1",
    "[...abc.de , b] = c", "({ ...abc.de, b } = c)", "function f(...[x, yz] , b) {}", "const { ...{ x } } = c", "const { ...[ x ] } = c", "function f(...a = 1) {}", "`\\1`", "`\\8`", "`\\01`", "`a\nb\\xZZ`",
    "`\\u{`", "`\\u12`", "`\\x1`", "`\\u{}`"
  ];

  /// <summary>What both refuse, the owned parser without the oracle's wording: it reads no arrow's parameters as an expression first.</summary>
  private static readonly string[] RefusedInOtherWords = [
    "const [...a = 1] = c", "(a, ...b, c) => d", "(...a = 1) => b", "({ ...{ x } }) => c", "([...a, b]) => c"
  ];

  private static IEnumerable<TestCaseData> Sources()
    => BinaryOperators.Select(op => $"x = a {op} b {(op is "**" ? "" : op + " c")};")
      .Concat(UnaryOperators.Select(op => $"x = {op} a.b;"))
      .Concat(AssignmentOperators.Select(op => $"a {op} b;"))
      .Concat(Expressions.Select(expression => $"x = {expression};"))
      .Concat(Statements)
      .Concat(Refusals)
      .Select(source => new TestCaseData(source).SetArgDisplayNames(source.Replace("\r", "\\r").Replace("\n", "\\n")));

  /// <summary>Scenario: a form no recorded tree holds gives the tree, or the refusal, Acornima gives it.</summary>
  [TestCaseSource(nameof(Sources))]
  public static void Source_WhenParsedByTheOwnedParser_ThenTheOutcomeIsAcornimas(string source)
    => JsOwnedParserParityTests.AssertSameTree(JsOwnedParserParityTests.OwnedOutcome(source), JsGrammarTests.Outcome(source));

  [TestCaseSource(nameof(RefusedInOtherWords))]
  public static void Source_WhenAcornimaRefusesIt_ThenTheOwnedParserRefusesItToo(string source) {
    Assert.That(JsGrammarTests.Outcome(source), Does.StartWith("error: "));
    Assert.That(JsOwnedParserParityTests.OwnedOutcome(source), Does.StartWith("error: "));
  }

  /// <summary>Scenario: the holes of an array keep their places, which the text of a tree does not show.</summary>
  [TestCase("[]", "")]
  [TestCase("[,]", "-")]
  [TestCase("[a,]", "a")]
  [TestCase("[a, , b]", "a-b")]
  [TestCase("[, , a, , ]", "--a-")]
  public static void ArrayHoles_KeepTheirPlaces(string array, string expected) {
    static string Shape(IEnumerable<Node?> elements) => string.Concat(elements.Select(element => element is null ? "-" : ((Identifier)element).Name));
    var literal = JsParser.ParseFile(new JsSource($"x = {array}")).Body[0];
    var assigned = JsParser.ParseFile(new JsSource($"{array} = x")).Body[0];
    var declared = JsParser.ParseFile(new JsSource($"let {array} = x")).Body[0];
    Assert.That(Shape(((ArrayExpression)((AssignmentExpression)((ExpressionStatement)literal).Expression).Right).Elements), Is.EqualTo(expected));
    Assert.That(Shape(((ArrayPattern)((AssignmentExpression)((ExpressionStatement)assigned).Expression).Left).Elements), Is.EqualTo(expected));
    Assert.That(Shape(((ArrayPattern)((VariableDeclarator)((VariableDeclaration)declared).Declarations[0]).Id).Elements), Is.EqualTo(expected));
  }

  /// <summary>Scenario: every form that nests in itself reads in a time its depth does not blow up.</summary>
  [TestCase("(", "a", ")")]
  [TestCase("(a = ", "b", ")")]
  [TestCase("{ x: ", "a", "}")]
  [TestCase("f(", "a", ")")]
  [TestCase("a ? b : ", "c", "")]
  [TestCase("a ? ", "b", " : c")]
  [TestCase("`${", "a", "}`")]
  [TestCase("a => ", "b", "")]
  [TestCase("(a) => ", "b", "")]
  [TestCase("function () { return ", "a", "; }")]
  [TestCase("async () => { ", "a", " }")]
  [TestCase("class { a = ", "b", "; }")]
  [TestCase("class { a() { return ", "b", "; } }")]
  [TestCase("{ get a() { return ", "b", "; } }")]
  [TestCase("new (", "a", ")()")]
  [TestCase("- ", "a", "")]
  [CancelAfter(10_000)]
  public static void NestedForm_ReadsInTimeThatFollowsItsLength(string open, string inner, string close) {
    var source = "x = " + string.Concat(Enumerable.Repeat(open, 24)) + inner + string.Concat(Enumerable.Repeat(close, 24));
    var parse = Task.Run(() => JsParser.ParseFileOnItsOwnStack(new JsSource(source)));
    Assert.That(parse.Wait(TimeSpan.FromSeconds(8)), Is.True, "the parse takes too long");
  }

  /// <summary>Scenario: a parse on a stack of its own gives the tree, or the refusal, of a parse on the caller's.</summary>
  [Test]
  public static void ParseOnItsOwnStack_ReadsDeepNesting_AndHandsARefusalOn() {
    static JsSource Nested(int depth) => new(new string('[', depth) + new string(']', depth));
    Assert.That(JsParser.ParseFileOnItsOwnStack(Nested(1000)).Body, Has.Count.EqualTo(1));
    Assert.Throws<SyntaxNestingException>(() => JsParser.ParseFileOnItsOwnStack(Nested(20000)));
    Assert.Throws<SyntaxNestingException>(() => JsParser.ParseFile(Nested(1000)));
    Assert.That(Assert.Throws<SyntaxErrorException>(() => JsParser.ParseFileOnItsOwnStack(new JsSource("a b")))!.Error.Position.Offset, Is.EqualTo(2));
  }

}
