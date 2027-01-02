using System;
using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Backends.Rust.Naming;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A type of the source named as a type of Rust's library gives way to it where the crate writes the library's, and keeps
/// its name anywhere else (#4974).
/// </summary>
[TestFixture]
public sealed class LibraryNameEmitTests {

  private static readonly RustProfile _result = RustProfile.Default.WithTrapPolicy(RustTrapPolicy.Result);

  private static string Emitted(string source, RustProfile? profile = null) {
    var module = PrototypeFixture.Import("S.cs", source);
    Assert.That(RustCrates.Check(module, profile), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module, profile));
  }

  [TestCase("Cell", "std::cell::Cell")]
  [TestCase("RefCell", "std::cell::RefCell")]
  [TestCase("Rc", "std::rc::Rc")]
  public void AClassNamedAsAnImportTheCrateWrites_GivesWay(string name, string import) {
    var text = RustCrates.ModuleText(RustCrates.Emit(RustLibraryNameCases.Named(name)));
    Assert.That(text, Does.Contain($"use {import};").And.Contain($"pub struct {name}2 {{").And.Not.Contain($"struct {name} "));
  }

  [Test]
  public void AClassWhoseLibraryNameTheCrateDoesNotWrite_KeepsItsName() {
    var text = Emitted("public class Cell { public int V; } public static class S { public static int F(int n) { var b = new Cell(); b.V = n; return b.V + G(b); } static int G(Cell c) { c.V += 1; return c.V; } }");
    Assert.That(text, Does.Contain("pub struct Cell {").And.Not.Contain("Cell2"));
  }

  [Test]
  public void AStructWhoseNameOnlyADeriveWrites_KeepsItsName()
    => Assert.That(Emitted("public struct Copy { public int A; } public static class S { public static int F(Copy c) => c.A * 2; }"), Does.Contain("pub struct Copy {").And.Not.Contain("Copy2"));

  [Test]
  public void ANameWithASuffixAnotherTypeHas_IsNotTaken() {
    var text = Emitted("public struct Vec { public int A; } public struct Vec2 { public int B; } public static class S { public static int F(Vec v, Vec2 w, int n) { var l = new int[n]; l[0] = v.A; return l[0] + w.B; } public static int[] G(int n) => new int[n]; }");
    Assert.That(text, Does.Contain("-> Vec<i32>").And.Contain("pub struct Vec3 {\n    pub a: i32").And.Contain("pub struct Vec2 {\n    pub b: i32"));
  }

  [Test]
  public void AGenericClass_GivesWay() {
    var text = Emitted("""
      public sealed class Vec<T> { private T[] _v = new T[2]; public void Put(T v) { this._v[1] = v; } public T Get() => this._v[1]; }
      public static class S { public static int F(int n) { var a = new Vec<int>(); a.Put(n); var b = new Vec<long>(); b.Put(n * 2L); return a.Get() + (int)b.Get(); } }
      """);
    Assert.That(text, Does.Contain("pub struct Vec2<T> {").And.Contain("Vec2::<i64>::").And.Contain("Vec<T>"));
  }

  [Test]
  public void AnIterator_GivesWay() {
    var text = Emitted("using System.Collections.Generic; public static class S { static IEnumerable<int> Option(int n) { for (var i = 0; i < n; ++i) yield return i; } public static int F(int n) { var s = 0; foreach (var x in Option(n)) s += x; return s; } }");
    Assert.That(text, Does.Contain("struct Option2 {").And.Contain("impl Iterator for Option2").And.Contain("-> Option<i32>"));
  }

  [Test]
  public void ATypeNamedError_GivesWayToTheErrorsOfTheCrate() {
    const string source = "public struct Error { public int A; } public static class S { public static int F(Error e) => checked(e.A * 2); }";
    Assert.That(Emitted(source, _result), Does.Contain("pub struct Error2 {").And.Contain("pub fn f(e: Error2) -> Result<i32, Error>"));
    Assert.That(Emitted(source), Does.Contain("pub struct Error {").And.Not.Contain("Error2"));
  }

  [TestCase("item,Item,item", "Item,Item2,Item3", TestName = "TypesOfOneName_AreNumberedInCamelCase")]
  [TestCase("item,item,item2", "Item,Item3,Item2", TestName = "ANumberedName_IsNotOneAnotherTypeHas")]
  [TestCase("cell,Cell", "Cell2,Cell3", TestName = "TypesOfOneReservedName_AreNumbered")]
  [TestCase("", "", TestName = "NoTypes")]
  public void Names(string names, string expected)
    => Assert.That(string.Join(',', RustNames.UniqueTypes(names.Split(',', StringSplitOptions.RemoveEmptyEntries), 2024, RustNames.LibraryTypes, new HashSet<string>())), Is.EqualTo(expected));

  [Test]
  public void ANameTakenBefore_IsNumbered() {
    var taken = new HashSet<string> { "Item" };
    Assert.That(RustNames.UniqueTypes(["item"], 2024, new HashSet<string>(), taken), Is.EqualTo(new[] { "Item2" }));
    Assert.That(taken, Is.EquivalentTo(new[] { "Item", "Item2" }));
  }

}
