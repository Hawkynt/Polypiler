using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Core.Backends.Rust.Printing;
using Polypiler.Core.Backends.Rust.Syntax;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Tooling.Corpus;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tests.Tooling.Cipher;

/// <summary>
/// The Rust side of <c>polypiler-tooling cipher kat</c> (#1365) without a toolchain: what the tests
/// reach of a translated crate, the test crate written for a fixed set of vectors, every recorded value
/// as a Rust literal of the type the translation takes, escaping, no vectors, a result that is no
/// sequence of bytes, and the reading of what <c>cargo test</c> reports - a pass, a failed comparison, a
/// panic of the translation, a build that failed. The real cargo runs in
/// <c>Polypiler.Tests.Acceptance/Rust/CipherKatRustTests</c>.
/// </summary>
[TestFixture]
public sealed class CipherKatRustTests {

  private static readonly string _mini = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "infra", "cipher-mini");

  private string _root = "";

  [SetUp]
  public void CreateRoot() => this._root = Scratch.Create("polypiler-cipher-kat-rust-");

  [TearDown]
  public void DeleteRoot() => Scratch.Delete(this._root);

  private static KatValue Recorded(string json) {
    using var document = JsonDocument.Parse(json);
    return KatValue.Of(document.RootElement);
  }

  private static IReadOnlyList<(KatAlgorithm Algorithm, KatVector Vector)> Checkable(string goldens)
    => [.. KatFile.Load(Path.Combine(_mini, goldens), "checksum/xorsum.js").Vectors.Where(entry => entry.Vector.Unchecked is null)];

  /// <summary>The API of a crate of one module, <c>m</c>, of the given text.</summary>
  private static KatRustApi Api(string module, int edition = 2024) => KatRustApi.Of("kat-crate", edition, [("kat_crate", new RsFile([], [], [])), ("kat_crate::m", RustSyntaxReader.Read(module))]);

  private const string Framework = """
    use std::cell::{Cell, RefCell};
    use std::rc::Rc;

    pub trait Algorithm {
        fn field_name(&self) -> &RefCell<Vec<u16>>;

        fn create_instance(&self, is_inverse: bool) -> Rc<dyn Instance>;
    }

    pub fn algorithms() -> Vec<Rc<dyn Algorithm>> {
        Vec::new()
    }

    """;

  private static KatVector Vector(string steps = "[]", string input = """{"t":"bytes","v":"0102"}""", string expected = "0a", bool inverse = false)
    => KatFile.Parse($$$"""{"schema":1,"file":"a.js","algorithms":[{"name":"A","vectors":[{"text":"t","inverse":{{{(inverse ? "true" : "false")}}},"steps":{{{steps}}},"input":{{{input}}},"expected":{"t":"bytes","v":"{{{expected}}}"},"node":{"outcome":"passed","deterministic":true}}]}]}""").Algorithms[0].Vectors[0];

  private static string Body(KatRustApi api, KatVector vector, string algorithm = "A")
    => RustPrinter.Print(KatRustCrate.Test(api, new KatAlgorithm(algorithm, [vector]), vector, 0));

  /// <summary>The framework with an instance trait of the given methods.</summary>
  private static KatRustApi Instance(string methods) => Api(Framework + "pub trait Instance {\n" + methods + "\n}\n");

  private const string Plain = """
        fn feed(&self, data: &[u8]);

        fn result(&self) -> Vec<u8>;
    """;

  // --- what the tests reach of a translation ----------------------------------------------------

  [Test]
  public void Api_OfTheStandInTranslation_IsItsRegistryNameAndModules() {
    var api = KatRustApi.Read(Path.Combine(_mini, "rust"));
    Assert.That((api.Crate, api.Edition, api.Algorithm, api.Registered, api.NameType), Is.EqualTo(("xorsum", 2024, "Algorithm", "Rc<dyn Algorithm>", "&RefCell<Vec<u16>>")));
    Assert.That(api.Imports, Is.EqualTo(new[] { "xorsum::xorsum" }), "lib.rs declares nothing but its module");
  }

  [Test]
  public void Api_ReadsThePackageName_AndTakesEdition2015WhereNoneIsGiven() {
    Scratch.Write(this._root, "Cargo.toml", "[package]\nname = \"kat-crate\"\n");
    Scratch.Write(this._root, "src/lib.rs", Framework.Replace("fn create_instance(&self, is_inverse: bool) -> Rc<dyn Instance>;", "", StringComparison.Ordinal));
    var api = KatRustApi.Read(this._root);
    Assert.That((api.Crate, api.Edition, api.Imports.Single()), Is.EqualTo(("kat_crate", 2015, "kat_crate")));
  }

  [Test]
  public void Api_OfACrateWithoutAPackageName_OrAFile_IsRefused() {
    Scratch.Write(this._root, "Cargo.toml", "[package]\nversion = \"0.1.0\"\n");
    Assert.That(() => KatRustApi.Read(this._root), Throws.TypeOf<KatRustException>().With.Message.EqualTo("the Cargo.toml of the translation names no package"));
    Scratch.Write(this._root, "Cargo.toml", "[package]\nname = \"k\"\n");
    Assert.That(() => KatRustApi.Read(this._root), Throws.InstanceOf<IOException>());
  }

  [TestCase("pub fn other() -> Vec<Rc<dyn Algorithm>> { Vec::new() }", "the translation has no registry the tests can reach, a pub fn algorithms()")]
  [TestCase("fn algorithms() -> Vec<Rc<dyn Algorithm>> { Vec::new() }", "the translation has no registry the tests can reach, a pub fn algorithms()")]
  [TestCase("pub fn algorithms(n: i32) -> Vec<Rc<dyn Algorithm>> { Vec::new() }", "the translation has no registry the tests can reach, a pub fn algorithms()")]
  [TestCase("pub fn algorithms() -> i32 { 0 }", "the registry algorithms() gives i32, not a Vec of objects")]
  [TestCase("pub fn algorithms() {}", "the registry algorithms() gives nothing, not a Vec of objects")]
  [TestCase("pub fn algorithms() -> Vec<i32> { Vec::new() }", "the registry algorithms() gives Vec<i32>, not a Vec of objects")]
  public void Api_WithoutARegistryOfObjects_IsRefused(string registry, string reason)
    => Assert.That(() => Api("pub trait Algorithm {\n    fn field_name(&self) -> Vec<u16>;\n}\n\n" + registry + "\n"), Throws.TypeOf<KatRustException>().With.Message.EqualTo(reason));

  /// <summary>A registry that may hold null gives Options of its algorithms: the tests look among those that are not none (#2563).</summary>
  [Test]
  public void Api_OfARegistryOfOptions_LooksAmongTheAlgorithmsThatAreNotNone() {
    var api = Api(Framework.Replace("pub fn algorithms() -> Vec<Rc<dyn Algorithm>> {", "pub fn algorithms() -> Vec<Option<Rc<dyn Algorithm>>> {", StringComparison.Ordinal) + "pub trait Instance {\n" + Plain + "\n}\n");
    Assert.That((api.Registered, api.Optional), Is.EqualTo(("Rc<dyn Algorithm>", true)));
    Assert.That(KatRustCrate.Source(api, []), Does.Contain("for algorithm in algorithms().into_iter().flatten() {"));
    Assert.That(Api(Framework + "pub trait Instance {\n" + Plain + "\n}\n").Optional, Is.False);
  }

  [TestCase("fn field_name(&self) -> &RefCell<Vec<u16>>;", true)]
  [TestCase("fn field_name(&self) -> Vec<u16>;", true)]
  [TestCase("fn field_name(&self) -> &[u16];", true)]
  [TestCase("fn field_name(&self) -> &Cell<i32>;", false)]
  [TestCase("fn field_label(&self) -> Vec<u16>;", false)]
  [TestCase("fn field_name(&self, n: i32) -> Vec<u16>;", false)]
  public void Api_NeedsANameOfTheAlgorithmsAsText(string accessor, bool read) {
    var text = "pub trait Algorithm {\n    " + accessor + "\n}\n\npub fn algorithms() -> Vec<Rc<dyn Algorithm>> {\n    Vec::new()\n}\n";
    if (read)
      Assert.That(Api(text).NameType, Is.EqualTo(accessor[(accessor.IndexOf("-> ", StringComparison.Ordinal) + 3)..^1]));
    else
      Assert.That(() => Api(text), Throws.TypeOf<KatRustException>().With.Message.EqualTo("the algorithms of the translation have no name the tests can read, an accessor field_name of Algorithm"));
  }

  [Test]
  public void Api_FindsMembers_OfSupertraits_OfImplBlocks_AndOfTraitsAStructImplements() {
    var api = Api("""
      pub trait Named {
          fn field_name(&self) -> Vec<u16>;
      }

      pub trait Base: Named + Missing {
          fn base(&self) {}
      }

      pub trait Algorithm: Base + Named {}

      pub struct Concrete;

      impl Concrete {
          pub fn own(self: &Rc<Self>, n: i32) {}
      }

      impl Algorithm for Concrete {}

      pub fn algorithms() -> Vec<Rc<Concrete>> {
          Vec::new()
      }

      """);
    Assert.That((api.Algorithm, api.NameType), Is.EqualTo(("Concrete", "Vec<u16>")));
    Assert.That(api.Member("Concrete", "own", 1)?.Name, Is.EqualTo("own"));
    Assert.That(api.Member("Concrete", "own", 0), Is.Null, "a method of another number of parameters is another");
    Assert.That(api.Member("Concrete", "base", 0)?.Name, Is.EqualTo("base"));
    Assert.That(api.Member("Algorithm", "field_name", 0)?.Name, Is.EqualTo("field_name"));
    Assert.That(api.Member("Algorithm", "none", 0), Is.Null);
    Assert.That(KatRustApi.Arguments(api.Member("Concrete", "own", 1)!).Select(parameter => parameter.Name), Is.EqualTo(new[] { "n" }));
  }

  [TestCase("Rc<dyn Algorithm>", "Algorithm")]
  [TestCase("Rc<Concrete>", "Concrete")]
  [TestCase("Box<dyn Algorithm>", null)]
  [TestCase("i32", null)]
  public void ObjectType_IsTheTypeAnRcHolds(string type, string? held) => Assert.That(KatRustApi.ObjectType(type), Is.EqualTo(held));

  // --- the test crate ---------------------------------------------------------------------------

  [Test]
  public void Manifest_DependsOnTheTranslation_InAWorkspaceOfItsOwn()
    => Assert.That(KatRustCrate.Manifest("adler"), Is.EqualTo("[package]\nname = \"kat-tests\"\nversion = \"0.1.0\"\nedition = \"2024\"\npublish = false\n\n[dependencies]\nadler = { path = \"crate\" }\n\n[workspace]\n"));

  [Test]
  public void Source_OfAFixedVectorSet_IsTheHelpers_TheLookupAndATestPerVector() {
    var source = KatRustCrate.Source(KatRustApi.Read(Path.Combine(_mini, "rust")), Checkable("altered"));
    var template = KatHarness.Template("KatCheck.rs.txt");
    Assert.That(source, Does.StartWith(template));
    Assert.That(source[template.Length..], Is.EqualTo("""
      use std::rc::Rc;
      use xorsum::xorsum::*;

      fn registered(name: &str) -> Rc<dyn Algorithm> {
          let wanted = utf16(name);
          for algorithm in algorithms() {
              if *algorithm.field_name().borrow() == wanted {
                  return algorithm;
              }
          }
          panic!("the translation registers no algorithm named '{name}'");
      }

      /// XorSum-0 #1
      #[test]
      fn kat_1() {
          let algorithm = registered("XorSum-0");
          let instance = algorithm.create_instance(false);
          instance.feed(&[1, 2, 3]);
          check(&instance.result()[..], &[1]);
      }

      /// XorSum-0 #2
      #[test]
      fn kat_2() {
          let algorithm = registered("XorSum-0");
          let instance = algorithm.create_instance(false);
          instance.explode();
          instance.feed(&[255]);
          check(&instance.result()[..], &[255]);
      }

      /// XorSum-0 #3
      #[test]
      fn kat_3() {
          let algorithm = registered("XorSum-0");
          let instance = algorithm.create_instance(false);
          panic!(
              "{}",
              "the translation of IAlgorithmInstance has no property 'rounds' to set",
          );
      }

      /// XorSum-9 #1
      #[test]
      fn kat_4() {
          let algorithm = registered("XorSum-9");
          let instance = algorithm.create_instance(false);
          instance.feed(&[1]);
          check(&instance.result()[..], &[1]);
      }

      """.Replace("\r\n", "\n", StringComparison.Ordinal)));
  }

  /// <summary>Test design 3: no vector at all is a crate with the lookup and no test.</summary>
  [Test]
  public void Source_WithoutVectors_HasNoTest() {
    var source = KatRustCrate.Source(KatRustApi.Read(Path.Combine(_mini, "rust")), []);
    Assert.That((source.Contains("fn registered(", StringComparison.Ordinal), source.Contains("#[test]", StringComparison.Ordinal)), Is.EqualTo((true, false)));
  }

  [Test]
  public void Write_PutsTheManifestAndTheTestsBesideTheTranslation_AndNamesEveryVector() {
    foreach (var file in Directory.EnumerateFiles(Path.Combine(_mini, "rust"), "*", SearchOption.AllDirectories))
      Scratch.Write(Path.Combine(this._root, KatRustCrate.Translation), Path.GetRelativePath(Path.Combine(_mini, "rust"), file), File.ReadAllBytes(file));
    var ids = KatRustCrate.Write(this._root, Checkable("goldens"));
    Assert.That(ids, Is.EqualTo(new[] { "XorSum-0 #1", "XorSum-0 #2", "XorSum-7 #1" }));
    Assert.That(File.ReadAllText(Path.Combine(this._root, "Cargo.toml")), Does.Contain("xorsum = { path = \"crate\" }"));
    Assert.That(File.ReadAllText(Path.Combine(this._root, "tests", "kat.rs")), Does.Contain("fn kat_3()"));
    Assert.That(KatRustCrate.Write(this._root, []), Is.Empty, "test design 3: no vector");
  }

  [Test]
  public void Test_EscapesTheNameOfTheAlgorithm_AndAPanicsText() {
    var api = Instance(Plain);
    var text = Body(api, Vector(steps: """[{"call":"Strange{x}","args":[]}]"""), "A \"quoted\" \\ name {0}\nnext");
    Assert.That(text, Does.Contain("/// A \"quoted\" \\ name {0} next #1\n"), "a line break of the name does not end the comment");
    Assert.That(text, Does.Contain("registered(\"A \\\"quoted\\\" \\\\ name {0}\\nnext\")"));
    Assert.That(text, Does.Contain("\"the translation of Instance has no method 'Strange{x}' of 0 arguments\""), "braces of a text are no placeholders");
    Assert.That(text, Does.Contain("\"{}\","));
  }

  /// <summary>Equivalence classes: a method that takes <c>self: Rc&lt;Self&gt;</c> is called on a clone of the instance, which it would move.</summary>
  [Test]
  public void Test_CallsAMethodThatTakesTheRc_OnAClone() {
    var text = Body(Instance("""
        fn feed(self: Rc<Self>, data: Option<&[u8]>);

        fn set_rounds(self: Rc<Self>, rounds: i32);

        fn result(&self) -> Vec<u8>;
      """), Vector(steps: """[{"set":"rounds","value":{"t":"number","v":2}}]"""));
    Assert.That(text, Does.Contain("Rc::clone(&instance).set_rounds(2);"));
    Assert.That(text, Does.Contain("Rc::clone(&instance).feed(Some(&[1, 2]));"));
    Assert.That(text, Does.Contain("instance.result()"));
  }

  [Test]
  public void Test_OfAnInverse_PassesTrue_AndOfAFactoryWithoutParameters_NothingAtAll() {
    Assert.That(Body(Instance(Plain), Vector(inverse: true)), Does.Contain("algorithm.create_instance(true);"));
    var api = Api(Framework.Replace("is_inverse: bool", "", StringComparison.Ordinal) + "pub trait Instance {\n" + Plain + "\n}\n");
    Assert.That(Body(api, Vector(inverse: true)), Does.Contain("algorithm.create_instance();"));
  }

  [TestCase("fn create_instance(&self, a: bool, b: bool) -> Rc<dyn Instance>;", "\"the translation of Algorithm has no method 'CreateInstance' of 1 arguments\"")]
  [TestCase("fn create_instance(&self, a: bool) -> i32;", "\"CreateInstance gives i32, not an object\"")]
  [TestCase("fn create_instance(&self, a: bool) -> Option<Rc<dyn Instance>>;", ".expect(\"CreateInstance gave no instance\");")]
  public void Test_TakesTheInstanceTheFactoryGives(string factory, string expected) {
    var api = Api(Framework.Replace("fn create_instance(&self, is_inverse: bool) -> Rc<dyn Instance>;", factory, StringComparison.Ordinal) + "pub trait Instance {\n" + Plain + "\n}\n");
    Assert.That(Body(api, Vector()), Does.Contain(expected));
  }

  [Test]
  public void Test_SetsAPropertyThroughItsCell_OrItsRefCell_AndCallsAStep() {
    var api = Instance(Plain + """

        fn field_rounds(&self) -> &Cell<i32>;

        fn field_key(&self) -> &RefCell<Vec<u8>>;

        fn field_label(&self) -> i32;

        fn set_iv(&self, iv: &[u8]) -> Result<(), Rc<PlyError>>;
    """);
    var text = Body(api, Vector(steps: """[{"set":"rounds","value":{"t":"number","v":12}},{"set":"key","value":{"t":"bytes","v":"00ff"}},{"call":"setIV","args":[{"t":"bytes","v":"01"}]}]"""));
    Assert.That(text, Does.Contain("instance.field_rounds().set(12);"));
    Assert.That(text, Does.Contain("*instance.field_key().borrow_mut() = vec![0, 255];"));
    Assert.That(text, Does.Contain("let _ = match instance.set_iv(&[1]) {\n        Ok(value) => value,\n        Err(_) => panic!(\"{}\", \"setIV threw\"),\n    };"));
    Assert.That(Body(api, Vector(steps: """[{"set":"label","value":{"t":"number","v":1}}]""")), Does.Contain("\"the translation of Instance has no property 'label' to set\""), "an accessor of no cell is no property");
  }

  /// <summary>
  /// Happy path, equivalence classes and the error path (#2487): a property the trait object's trait lacks is set on the
  /// class the object is, through the conversions of <c>PlyObject</c> - a setter function of one class, the cell of
  /// another - and one no class has is a panic that names it.
  /// </summary>
  [Test]
  public void Test_SetsAPropertyTheTraitLacks_OnTheClassTheObjectIs() {
    var api = Api(Framework + """
      pub trait PlyObject {
          fn into_instance(self: Rc<Self>) -> Option<Rc<dyn Instance>>;

          fn into_other(self: Rc<Self>) -> Option<Rc<Other>>;

          fn into_concrete(self: Rc<Self>) -> Option<Rc<Concrete>>;

          fn into_third(self: Rc<Self>) -> Option<Rc<Third>>;
      }

      pub trait Instance: PlyObject {
          fn feed(&self, data: &[u8]);

          fn result(&self) -> Vec<u8>;
      }

      pub struct Other;

      pub struct Concrete;

      pub struct Third {
          rounds: Cell<i32>,
      }

      impl Third {
          pub fn field_rounds(&self) -> &Cell<i32> {
              &self.rounds
          }
      }

      impl Instance for Concrete {}

      impl Instance for Third {}

      pub fn concrete_set_key(this: &Concrete, key: &[u8]) {}

      """);
    Assert.That(api.Conversions(), Is.EqualTo(new[] { ("Other", "into_other"), ("Concrete", "into_concrete"), ("Third", "into_third") }), "a conversion to a trait is none to a class");
    var text = Body(api, Vector(steps: """[{"set":"key","value":{"t":"bytes","v":"01"}},{"set":"rounds","value":{"t":"number","v":12}}]"""));
    Assert.That(text, Does.Contain("match Rc::clone(&instance).into_concrete() {"));
    Assert.That(text, Does.Contain("Some(concrete) => concrete_set_key(&*concrete, &[1]),"));
    Assert.That(text, Does.Contain("Some(concrete) => concrete.field_rounds().set(12),"));
    Assert.That(text, Does.Not.Contain("into_other"), "a class without the property is not tried");
    Assert.That(text, Does.Contain("\"the instance of Instance is none of the classes that have the step\""));
    Assert.That(Body(api, Vector(steps: """[{"set":"label","value":{"t":"number","v":1}}]""")), Does.Contain("\"the translation of Instance has no property 'label' to set\""));
    Assert.That(Api(Framework + "pub trait Instance {\n" + Plain + "\n}\n").Conversions(), Is.Empty, "a translation without PlyObject has no conversions");
  }

  /// <summary>
  /// Happy path, equivalence classes and the error path (#3561): a property set on the classes the instance may be -
  /// every class below its stated one, at any depth - and never on a class beside it that has a field of the name, as
  /// the aad of a test case is not the aad of aead/deoxys-ii.js's instance; a property none of them has is the named
  /// error it always was.
  /// </summary>
  [Test]
  public void Test_SetsAPropertyOnTheClassesBelowTheStatedOne_NotOnAClassBesideIt() {
    var api = Api(Framework + """
      pub trait PlyObject {
          fn into_instance(self: Rc<Self>) -> Option<Rc<dyn Instance>>;

          fn into_test_case(self: Rc<Self>) -> Option<Rc<TestCase>>;

          fn into_narrow(self: Rc<Self>) -> Option<Rc<Narrow>>;

          fn into_wide(self: Rc<Self>) -> Option<Rc<Wide>>;
      }

      pub trait Instance: PlyObject {
          fn feed(&self, data: &[u8]);

          fn result(&self) -> Vec<u8>;
      }

      pub trait Middle: Instance {}

      pub struct TestCase {
          pub aad: RefCell<Vec<u8>>,
      }

      pub struct Narrow {
          aad: RefCell<Vec<u8>>,
      }

      pub struct Wide {
          aad: RefCell<Vec<u8>>,
      }

      impl Instance for Narrow {}

      impl Middle for Wide {}

      impl Narrow {
          pub fn field_aad(&self) -> &RefCell<Vec<u8>> {
              &self.aad
          }
      }

      impl Wide {
          pub fn field_aad(&self) -> &RefCell<Vec<u8>> {
              &self.aad
          }
      }

      """);
    var text = Body(api, Vector(steps: """[{"set":"aad","value":{"t":"bytes","v":"01"}}]"""));
    Assert.That(text, Does.Contain("match Rc::clone(&instance).into_narrow() {"), "a class right below the stated one");
    Assert.That(text, Does.Contain("match Rc::clone(&instance).into_wide() {"), "a class below one below it");
    Assert.That(text, Does.Contain("Some(concrete) => *concrete.field_aad().borrow_mut() = vec![1],"));
    Assert.That(text, Does.Not.Contain("into_test_case"), "a class beside the stated one is not tried, though it has the field");
    Assert.That(Body(api, Vector(steps: """[{"set":"label","value":{"t":"number","v":1}}]""")), Does.Contain("\"the translation of Instance has no property 'label' to set\""));
  }

  /// <summary>
  /// Happy path and error path (#2671): an instance create_instance gives as its struct, as hash/siphash.js's SipHashInstance,
  /// is of that class alone - its property is set through its own public field and a step it lacks is refused by name, never
  /// tried on another class PlyObject converts to that has a property or a method of the name.
  /// </summary>
  [Test]
  public void Test_OfAnInstanceOfAStruct_SetsItsOwnField_AndTriesNoOtherClass() {
    var api = Api(Framework.Replace("-> Rc<dyn Instance>;", "-> Rc<Sip>;", StringComparison.Ordinal) + """
      pub trait PlyObject {
          fn into_other(self: Rc<Self>) -> Option<Rc<Other>>;
      }

      pub struct Other {
          pub key: RefCell<Vec<u8>>,
      }

      impl Other {
          pub fn reset(&self) {}
      }

      pub struct Sip {
          pub key: RefCell<Option<Vec<u8>>>,
      }

      impl Sip {
          pub fn feed(&self, data: &[u8]) {}

          pub fn result(&self) -> Vec<u8> {
              Vec::new()
          }
      }

      """);
    Assert.That((api.IsStruct("Sip"), api.IsStruct("Other"), api.IsStruct("Instance")), Is.EqualTo((true, true, false)));
    var text = Body(api, Vector(steps: """[{"set":"key","value":{"t":"bytes","v":"0102"}}]"""));
    Assert.That(text, Does.Contain("*instance.key.borrow_mut() = Some(vec![1, 2]);"));
    Assert.That(text, Does.Not.Contain("into_other"));
    var refused = Body(api, Vector(steps: """[{"call":"reset","args":[]}]"""));
    Assert.That(refused, Does.Contain("\"the translation of Sip has no method 'reset' of 0 arguments\"").And.Not.Contain("into_other"));
  }

  /// <summary>
  /// Happy path, equivalence classes and the error path (#2563): a property no setter and no accessor has is set through the
  /// public field of the class the object is, a cell of a value or of a list; a private field is no property to set.
  /// </summary>
  [Test]
  public void Test_SetsAPropertyThroughThePublicFieldOfTheClass_NotAPrivateOne() {
    var api = Api(Framework + """
      pub trait PlyObject {
          fn into_instance(self: Rc<Self>) -> Option<Rc<dyn Instance>>;

          fn into_mode(self: Rc<Self>) -> Option<Rc<Mode>>;
      }

      pub trait Instance: PlyObject {
          fn feed(&self, data: &[u8]);

          fn result(&self) -> Vec<u8>;
      }

      pub struct Mode {
          pub iv1: RefCell<Option<Vec<u8>>>,
          pub rounds: Cell<i32>,
          secret: Cell<i32>,
      }

      impl Instance for Mode {}

      """);
    Assert.That(api.Field("Mode", "iv1"), Is.EqualTo("RefCell<Option<Vec<u8>>>"));
    Assert.That(api.Field("Mode", "secret"), Is.Null, "a private field is none the tests can reach");
    Assert.That(api.Field("Other", "iv1"), Is.Null, "a type the translation has not is none");
    var text = Body(api, Vector(steps: """[{"set":"iv1","value":{"t":"bytes","v":"0102"}},{"set":"rounds","value":{"t":"number","v":12}}]"""));
    Assert.That(text, Does.Contain("match Rc::clone(&instance).into_mode() {"));
    Assert.That(text, Does.Contain("Some(concrete) => *concrete.iv1.borrow_mut() = Some(vec![1, 2]),"));
    Assert.That(text, Does.Contain("Some(concrete) => concrete.rounds.set(12),"));
    Assert.That(Body(api, Vector(steps: """[{"set":"secret","value":{"t":"number","v":1}}]""")), Does.Contain("\"the translation of Instance has no property 'secret' to set\""));
  }

  /// <summary>
  /// Happy path and equivalence classes (#2625): an instance the algorithm makes as its own class, not as a trait object,
  /// sets the public field of that class itself, though another class the conversions of <c>PlyObject</c> name has a field
  /// of the name; a property the class lacks is none, as the struct is of that class alone (#2671).
  /// </summary>
  [Test]
  public void Test_SetsThePublicFieldOfTheClassTheInstanceIs_NotAnotherClasssField() {
    var api = Api("""
      use std::cell::{Cell, RefCell};
      use std::rc::Rc;

      pub trait PlyObject {
          fn into_vector(self: Rc<Self>) -> Option<Rc<Vector>>;
      }

      pub trait Algorithm {
          fn field_name(&self) -> &RefCell<Vec<u16>>;

          fn create_instance(&self, is_inverse: bool) -> Rc<Haval>;
      }

      pub fn algorithms() -> Vec<Rc<dyn Algorithm>> {
          Vec::new()
      }

      pub struct Haval {
          pub passes: Cell<i32>,
      }

      impl Haval {
          pub fn feed(&self, data: &[u8]) {}

          pub fn result(&self) -> Vec<u8> {
              Vec::new()
          }
      }

      pub struct Vector {
          pub passes: Cell<i32>,
          pub bits: Cell<i32>,
      }

      """);
    var text = Body(api, Vector(steps: """[{"set":"passes","value":{"t":"number","v":3}},{"set":"bits","value":{"t":"number","v":128}}]"""));
    Assert.That(text, Does.Contain("instance.passes.set(3);"));
    Assert.That(text, Does.Not.Contain("Some(concrete) => concrete.passes"), "the class's own field, not the other class's");
    Assert.That(text, Does.Contain("\"the translation of Haval has no property 'bits' to set\""), "a field the class lacks is none");
  }

  /// <summary>
  /// Happy path, error paths and equivalence classes (#2563): a step the trait lacks is called on the class the object is,
  /// and an instance a step is given - the block cipher of a mode - is made by the CreateInstance of the algorithm the
  /// translation registers under its name, set as recorded on each class that is the parameter's type and can be set so,
  /// and given as the trait object the parameter takes; a class of another type is not tried, and a parameter that is no
  /// object cannot take an instance.
  /// </summary>
  [Test]
  public void Test_CallsAStepTheTraitLacks_OnTheClass_WithAnInstanceOfARegisteredAlgorithm() {
    var api = Api(Framework + """
      pub trait PlyObject {
          fn into_mode(self: Rc<Self>) -> Option<Rc<Mode>>;

          fn into_aes(self: Rc<Self>) -> Option<Rc<Aes>>;

          fn into_other(self: Rc<Self>) -> Option<Rc<Other>>;
      }

      pub trait Instance: PlyObject {
          fn feed(&self, data: &[u8]);

          fn result(&self) -> Vec<u8>;
      }

      pub trait Cipher: Instance {}

      pub struct Mode;

      pub struct Aes;

      pub struct Other;

      impl Cipher for Aes {}

      pub fn mode_set_block_cipher(this: &Mode, cipher: Rc<dyn Cipher>) {}

      pub fn mode_set_rounds(this: &Mode, rounds: i32) {}

      pub fn aes_set_key(this: &Aes, key: &[u8]) {}

      pub fn other_set_key(this: &Other, key: &[u8]) {}

      """);
    const string Instance = """{"t":"instance","file":"b.js","algorithm":"AES","inverse":false,"steps":[{"set":"key","value":{"t":"bytes","v":"01"}}]}""";
    var text = Body(api, Vector(steps: $$"""[{"call":"setBlockCipher","args":[{{Instance}}]}]"""));
    Assert.That(text, Does.Contain("match Rc::clone(&instance).into_mode() {"));
    Assert.That(text, Does.Contain("let made = registered(\"AES\").create_instance(false);"));
    Assert.That(text, Does.Contain("match Rc::clone(&made).into_aes() {"));
    Assert.That(text, Does.Contain("aes_set_key(&*concrete, &[1]);"));
    Assert.That(text, Does.Contain("concrete as Rc<dyn Cipher>"));
    Assert.That(text, Does.Contain("\"the instance of AES is none of the classes Rc<dyn Cipher> takes\""));
    Assert.That(text, Does.Not.Contain("other_set_key"), "a class that is no cipher is not tried");
    Assert.That(Body(api, Vector(steps: $$"""[{"call":"setRounds","args":[{{Instance}}]}]""")), Does.Contain("\"the translation of Instance has no method 'setRounds' of 1 arguments\""), "a number takes no instance");
    Assert.That(() => KatRustCrate.Value(Recorded(Instance), "i32", api), Throws.TypeOf<KatRustException>().With.Message.EqualTo("an instance cannot be given as i32"));
    Assert.That(() => KatRustCrate.Value(Recorded(Instance), "Rc<dyn Cipher>"), Throws.TypeOf<KatRustException>().With.Message.EqualTo("a recorded value of the kind 'instance' cannot be given as Rc<dyn Cipher>"), "without the API no instance can be made");
  }

  /// <summary>
  /// Happy path and equivalence classes (#2563): a method a class has of its own, <c>setKey</c>, beside the trait's setter of
  /// the property <c>key</c>, which has the same Rust name, is called on the class the object is; an object of a class
  /// without one, or whose impl has the member itself, takes the trait's.
  /// </summary>
  [Test]
  public void Test_CallsAClassesOwnMethod_OverTheTraitsSetterOfTheSameName() {
    var api = Api(Framework + """
      pub trait PlyObject {
          fn into_mode(self: Rc<Self>) -> Option<Rc<Mode>>;

          fn into_block(self: Rc<Self>) -> Option<Rc<Block>>;

          fn into_unrelated(self: Rc<Self>) -> Option<Rc<Unrelated>>;
      }

      pub trait Instance: PlyObject {
          fn feed(&self, data: &[u8]);

          fn result(&self) -> Vec<u8>;

          fn set_key(&self, value: &[u8]) {
              instance_set_key(self, value)
          }
      }

      pub struct Mode;

      pub struct Block;

      pub struct Unrelated;

      impl Instance for Mode {}

      impl Instance for Block {
          fn set_key(&self, value: &[u8]) {}
      }

      pub fn instance_set_key(this: &dyn Instance, value: &[u8]) {}

      pub fn mode_set_key(this: &Mode, key: &[u8]) {}

      pub fn block_set_key(this: &Block, key: &[u8]) {}

      pub fn unrelated_set_key(this: &Unrelated, key: &[u8]) {}

      """);
    var text = Body(api, Vector(steps: """[{"call":"setKey","args":[{"t":"bytes","v":"01"}]}]"""));
    Assert.That(text, Does.Contain("match Rc::clone(&instance).into_mode() {"));
    Assert.That(text, Does.Contain("mode_set_key(&*concrete, &[1])"));
    Assert.That(text, Does.Contain("None => instance.set_key(&[1]),"), "an object of another class takes the trait's member");
    Assert.That(text, Does.Not.Contain("block_set_key"), "a class whose impl has the member is dispatched to by the trait");
    Assert.That(text, Does.Not.Contain("unrelated_set_key"), "a class that is no instance is not tried");
    Assert.That(Body(api, Vector(steps: """[{"set":"key","value":{"t":"bytes","v":"01"}}]""")), Does.Contain("instance.set_key(&[1]);").And.Not.Contain("mode_set_key"), "a property is set through the trait");
  }

  /// <summary>
  /// Happy path and equivalence classes (#2381): a method no class overrides and the setter of a property are
  /// functions of the module, <c>owner_name(this, …)</c>, of the instance's own type or of a trait it implements,
  /// given the object behind the <c>Rc</c> or the <c>Rc</c> itself as they take it;
  /// a shared list a result gives is read as a copy of its elements.
  /// </summary>
  [Test]
  public void Test_CallsFunctionsOfTheModule_AndReadsASharedList() {
    var api = Api(Framework.Replace("Rc<dyn Instance>", "Rc<Concrete>", StringComparison.Ordinal) + """
      pub trait Instance {
          fn result(&self) -> Rc<RefCell<Vec<u8>>>;

          fn field_shift(&self) -> &Cell<i32>;
      }

      pub struct Concrete;

      impl Instance for Concrete {}

      pub fn instance_feed<T: Instance + ?Sized>(this: &T, data: Option<&[u8]>) {}

      pub fn concrete_set_shift(this: &Concrete, shift_amount: i32) {}

      pub fn concrete_set_rounds(this: &Rc<Concrete>, rounds: i32) {}

      pub fn concrete_set_key(_this: &Concrete, _key: &[u8]) {}

      pub fn concrete_unrelated(n: i32) {}

      """);
    var text = Body(api, Vector(steps: """[{"set":"shift","value":{"t":"number","v":3}},{"set":"rounds","value":{"t":"number","v":4}},{"set":"key","value":{"t":"bytes","v":"01"}}]"""));
    Assert.That(text, Does.Contain("concrete_set_shift(&*instance, 3);"), "the setter wins over a field of the same Rust name");
    Assert.That(text, Does.Contain("concrete_set_rounds(&instance, 4);"), "a setter that passes its object on takes the Rc");
    Assert.That(text, Does.Contain("concrete_set_key(&*instance, &[1]);"), "a setter that never reads its object names it _this");
    Assert.That(text, Does.Contain("instance_feed(&*instance, Some(&[1, 2]));"));
    Assert.That(text, Does.Contain("instance.result().borrow().clone()"));
    Assert.That(api.Function("Concrete", "feed", 1)?.Name, Is.EqualTo("instance_feed"));
    Assert.That(api.Function("Concrete", "feed", 2), Is.Null, "a function of another number of parameters is another");
    Assert.That(api.Function("Concrete", "unrelated", 0), Is.Null, "a function without the object is no method");
  }

  /// <summary>
  /// Equivalence classes (#2549): the Rust name of a class drops the underscores of its JavaScript name,
  /// <c>Fork128256</c> of <c>Fork128_256</c>, which the names of its functions keep; a function of the module is
  /// found under either spelling, and still only with its number of parameters.
  /// </summary>
  [Test]
  public void Api_FindsTheFunctionsOfAClassWhoseNameHadUnderscores() {
    var api = Api(Framework.Replace("Rc<dyn Instance>", "Rc<Fork128256>", StringComparison.Ordinal) + """
      pub struct Fork128256;

      pub fn fork128_256_set_fork_output(this: &Fork128256, value: &[u16]) {}

      """);
    Assert.That(api.Function("Fork128256", "set_fork_output", 1)?.Name, Is.EqualTo("fork128_256_set_fork_output"));
    Assert.That(api.Function("Fork128256", "set_fork_output", 2), Is.Null);
    Assert.That(api.Function("Fork128256", "set_rounds", 1), Is.Null);
  }

  /// <summary>
  /// Equivalence classes (#2442): a property whose setter is a method of the instance's trait is set through it, as
  /// JavaScript calls the setter - even where a field of its name has an accessor; a setter that may throw fails the
  /// test where it does; a property with neither is set through its field.
  /// </summary>
  [Test]
  public void Test_SetsAPropertyThroughTheSetterOfTheTrait_BeforeTheField() {
    var text = Body(Instance("""
          fn field_key(&self) -> &RefCell<Option<Vec<u8>>>;

          fn set_key(&self, key_bytes: Option<&[u8]>) -> Result<(), Rc<PlyError>>;

          fn field_rounds(&self) -> &Cell<i32>;

          fn feed(&self, data: &[u8]);

          fn result(&self) -> Vec<u8>;
      """), Vector(steps: """[{"set":"key","value":{"t":"bytes","v":"0102"}},{"set":"rounds","value":{"t":"number","v":3}}]"""));
    Assert.That(text, Does.Contain("match instance.set_key(Some(&[1, 2])) {"));
    Assert.That(text, Does.Contain("Err(_) => panic!(\"{}\", \"key threw\"),"));
    Assert.That(text, Does.Not.Contain("field_key"));
    Assert.That(text, Does.Contain("instance.field_rounds().set(3);"));
  }

  /// <summary>A recorded Number of a setter of a BigInt goes to the method that converts it (#4777), a recorded BigInt to the setter; without the method the value is named as one that cannot be given.</summary>
  [TestCase("""{"t":"number","v":59}""", true, "instance.set_polynomial_number(59.0);")]
  [TestCase("""{"t":"bigint","v":"59"}""", true, "instance.set_polynomial(")]
  [TestCase("""{"t":"number","v":59}""", false, "a recorded value of the kind 'number' cannot be given as PlyBigInt")]
  public void Test_SetsABigIntFromARecordedNumber_ThroughTheMethodThatTakesOne(string value, bool method, string expected)
    => Assert.That(Body(Instance("    fn set_polynomial(&self, v: PlyBigInt);\n\n" + (method ? "    fn set_polynomial_number(&self, v: f64);\n\n" : "") + Plain),
      Vector(steps: "[{\"set\":\"polynomial\",\"value\":" + value + "}]")), Does.Contain(expected));

  [Test]
  public void Test_SetsABigIntFromARecordedNumber_ThroughTheFunctionOfTheClass() {
    var api = Api(Framework + """
      pub trait PlyObject {
          fn into_concrete(self: Rc<Self>) -> Option<Rc<Concrete>>;
      }

      pub trait Instance: PlyObject {
          fn feed(&self, data: &[u8]);

          fn result(&self) -> Vec<u8>;
      }

      pub struct Concrete;

      impl Instance for Concrete {}

      pub fn concrete_set_polynomial(this: &Concrete, v: PlyBigInt) {}

      pub fn concrete_set_polynomial_number(this: &Concrete, v: f64) {}
      """);
    Assert.That(Body(api, Vector(steps: """[{"set":"polynomial","value":{"t":"number","v":59}}]""")), Does.Contain("concrete_set_polynomial_number(&*concrete, 59.0)"));
  }

  /// <summary>Test design 4: a result that is no sequence of numbers fails its test, which says what it is.</summary>
  [TestCase("fn result(&self) -> i32;", "\"Result gives i32, not a sequence of bytes\"")]
  [TestCase("fn result(&self) -> Vec<Vec<u8>>;", "\"Result gives Vec<Vec<u8>>, not a sequence of bytes\"")]
  [TestCase("fn result(&self);", "\"Result gives nothing, not a sequence of bytes\"")]
  [TestCase("fn result(&self) -> Vec<f64>;", "check(&instance.result()[..], &[10]);")]
  [TestCase("fn result(&self) -> &[i32];", "check(&instance.result()[..], &[10]);")]
  [TestCase("fn result(&self) -> &Vec<u8>;", "check(&instance.result()[..], &[10]);")]
  [TestCase("fn result(&self) -> [u32; 4];", "check(&instance.result()[..], &[10]);")]
  [TestCase("fn result(&self) -> Option<Vec<u8>>;", ".expect(\"Result gave nothing, not a sequence of bytes\")")]
  [TestCase("fn result(&self) -> Vec<Option<u32>>;", "check(&instance.result()[..], &[10]);")]
  [TestCase("fn result(&self) -> &[Option<u8>];", "check(&instance.result()[..], &[10]);")]
  [TestCase("fn result(&self) -> Option<Vec<Option<u8>>>;", ".expect(\"Result gave nothing, not a sequence of bytes\")")]
  [TestCase("fn result(&self) -> Vec<Option<Vec<u8>>>;", "\"Result gives Vec<Option<Vec<u8>>>, not a sequence of bytes\"")]
  [TestCase("fn result(&self) -> Vec<Option<bool>>;", "\"Result gives Vec<Option<bool>>, not a sequence of bytes\"")]
  [TestCase("fn result(&self) -> Result<Vec<u8>, Rc<PlyError>>;", "Err(_) => panic!(\"{}\", \"Result threw\"),")]
  [TestCase("fn result(&self) -> Result<Vec<u8>>;", "Err(_) => panic!(\"{}\", \"Result threw\"),")]
  public void Test_ComparesWhatResultGives_AsASequenceOfNumbers(string result, string expected)
    => Assert.That(Body(Instance("    fn feed(&self, data: &[u8]);\n\n    " + result), Vector()), Does.Contain(expected));

  [Test]
  public void Test_OfAResultTheTranslationHandsBackAsAResult_TakesItsValueInParentheses() {
    var text = Body(Instance("    fn feed(&self, data: &[u8]);\n\n    fn result(&self) -> Result<Vec<u8>, Rc<PlyError>>;"), Vector());
    Assert.That(text, Does.Contain("&(match instance.result() {"));
  }

  // --- recorded values as literals ----------------------------------------------------------------

  [TestCase("""{"t":"number","v":255}""", "u8", "255")]
  [TestCase("""{"t":"number","v":0}""", "u8", "0")]
  [TestCase("""{"t":"number","v":-128}""", "i8", "-128")]
  [TestCase("""{"t":"number","v":4294967295}""", "u32", "4294967295")]
  [TestCase("""{"t":"number","v":16}""", " usize ", "16")]
  [TestCase("""{"t":"number","v":0.5}""", "f64", "0.5")]
  [TestCase("""{"t":"number","v":3}""", "f32", "3.0")]
  [TestCase("""{"t":"number","v":1e21}""", "f64", "1e21")]
  [TestCase("""{"t":"number","v":1e-7}""", "f64", "1e-07")]
  [TestCase("""{"t":"number","v":"NaN"}""", "f64", "f64::NAN")]
  [TestCase("""{"t":"number","v":"Infinity"}""", "f32", "f32::INFINITY")]
  [TestCase("""{"t":"number","v":"-Infinity"}""", "f64", "f64::NEG_INFINITY")]
  [TestCase("""{"t":"number","v":"-0"}""", "f64", "-0.0")]
  [TestCase("""{"t":"bigint","v":"18446744073709551615"}""", "u64", "18446744073709551615")]
  [TestCase("""{"t":"bigint","v":"-170141183460469231731687303715884105728"}""", "i128", "-170141183460469231731687303715884105728")]
  [TestCase("""{"t":"bigint","v":"2"}""", "f64", "2.0")]
  [TestCase("""{"t":"bigint","v":"0"}""", "PlyBigInt", "PlyBigInt {\n    negative: false,\n    magnitude: Vec::new(),\n}")]
  [TestCase("""{"t":"bigint","v":"-4294967297"}""", "PlyBigInt", "PlyBigInt {\n    negative: true,\n    magnitude: vec![1, 1],\n}")]
  [TestCase("""{"t":"bool","v":true}""", "bool", "true")]
  [TestCase("""{"t":"bool","v":false}""", "bool", "false")]
  [TestCase("""{"t":"null","v":null}""", "Option<u8>", "None")]
  [TestCase("""{"t":"undefined","v":null}""", "Option<Vec<u8>>", "None")]
  [TestCase("""{"t":"number","v":7}""", "Option<u8>", "Some(7)")]
  [TestCase("""{"t":"bytes","v":"00ff10"}""", "&[u8]", "&[0, 255, 16]")]
  [TestCase("""{"t":"bytes","v":""}""", "&[u8]", "&[]")]
  [TestCase("""{"t":"bytes","v":"01"}""", "&mut [u32]", "&mut [1]")]
  [TestCase("""{"t":"bytes","v":"0102"}""", "Vec<u8>", "vec![1, 2]")]
  [TestCase("""{"t":"bytes","v":"0102"}""", "[u8; 2]", "[1, 2]")]
  [TestCase("""{"t":"bytes","v":"0102"}""", "Rc<RefCell<Vec<u8>>>", "Rc::new(std::cell::RefCell::new(vec![1, 2]))")]
  [TestCase("""{"t":"bytes","v":"01"}""", "Option<Rc<RefCell<Vec<u8>>>>", "Some(Rc::new(std::cell::RefCell::new(vec![1])))")]
  [TestCase("""{"t":"typed","v":[1,"NaN",-2]}""", "&[f64]", "&[1.0, f64::NAN, -2.0]")]
  [TestCase("""{"t":"typed","v":[65535]}""", "Vec<u16>", "vec![65535]")]
  [TestCase("""{"t":"array","v":[{"t":"bytes","v":"01"},{"t":"typed","v":[2]}]}""", "&[Vec<u8>]", "&[vec![1], vec![2]]")]
  [TestCase("""{"t":"array","v":[{"t":"number","v":1},{"t":"number","v":-2}]}""", "&[i8]", "&[1, -2]")]
  [TestCase("""{"t":"array","v":[]}""", "Vec<i32>", "vec![]")]
  [TestCase("""{"t":"string","v":"ab\"\\\n\b\f\r\t\/"}""", "&[u16]", "&utf16(\"ab\\\"\\\\\\n\\u{8}\\u{c}\\r\\t/\")")]
  [TestCase("""{"t":"string","v":""}""", "Vec<u16>", "utf16(\"\")")]
  [TestCase("""{"t":"string","v":"😀"}""", "Vec<u16>", "utf16(\"\U0001F600\")")]
  [TestCase("""{"t":"string","v":"a\ud800"}""", "&[u16]", "&[97, 55296]")]
  [TestCase("""{"t":"string","v":"\udc00\ud800"}""", "Vec<u16>", "vec![56320, 55296]")]
  public void Value_IsALiteralOfTheTypeTheTranslationTakes(string json, string type, string literal)
    => Assert.That(RustPrinter.Print(KatRustCrate.Value(Recorded(json), type)), Is.EqualTo(literal));

  private static string Hex(int length) => Convert.ToHexStringLower([.. Enumerable.Range(0, length).Select(index => (byte)index)]);

  private static string Data(int length) => KatRustCrate.DataFile([.. Enumerable.Range(0, length).Select(index => (byte)index)]);

  [Test]
  public void Value_OfBytesOverTheLiteralLimit_IsReadFromTheirFile_AtTheLimitALiteral() {
    string Printed(int length, string type) => RustPrinter.Print(KatRustCrate.Value(Recorded($$"""{"t":"bytes","v":"{{Hex(length)}}"}"""), type));
    Assert.That(Printed(KatRustCrate.LiteralBytes, "&[u8]"), Does.StartWith("&[\n    0, 1, 2,"), "test design 2: on the limit");
    Assert.That(Printed(KatRustCrate.LiteralBytes - 1, "Vec<u8>"), Does.StartWith("vec![\n    0, 1,"), "test design 2: inside the limit");
    Assert.That(Printed(KatRustCrate.LiteralBytes + 1, "&[u8]"), Is.EqualTo($"&*include_bytes!(\"{Data(KatRustCrate.LiteralBytes + 1)}\")"), "test design 2: outside the limit");
    Assert.That(Printed(KatRustCrate.LiteralBytes + 1, "Vec<u8>"), Is.EqualTo($"include_bytes!(\"{Data(KatRustCrate.LiteralBytes + 1)}\").to_vec()"), "test design 4: a vector");
    Assert.That(Printed(KatRustCrate.LiteralBytes + 1, "[u8; 65537]"), Is.EqualTo($"*include_bytes!(\"{Data(KatRustCrate.LiteralBytes + 1)}\")"), "test design 4: an array");
    Assert.That(Printed(KatRustCrate.LiteralBytes + 1, "Rc<RefCell<Vec<f64>>>"), Does.StartWith("Rc::new(").And.Contain($"include_bytes!(\"{Data(KatRustCrate.LiteralBytes + 1)}\")").And.Contain(".map(f64::from)").And.Contain(".collect::<Vec<f64>>()"), "test design 4: a shared list of a wider number, kangaroo's Feed");
    Assert.That(Printed(KatRustCrate.LiteralBytes + 1, "&[u32]"), Does.StartWith("&include_bytes!("), "test design 4: a slice of a wider number");
    Assert.That(Printed(KatRustCrate.LiteralBytes + 1, "[u32; 65537]"), Does.StartWith("[\n    0, 1, 2,"), "test design 4: an array of a wider number stays a literal");
    Assert.That(() => Printed(KatRustCrate.LiteralBytes + 1, "&[i8]"), Throws.TypeOf<KatRustException>().With.Message.EqualTo("the number 128 is outside the range of i8 the translation takes"), "test design 3: a narrower number stays a literal, which refuses the bytes");
    Assert.That(Data(1), Does.Match("^data/[0-9a-f]{64}\\.bin$"));
  }

  [Test]
  public void Write_PutsTheBytesOverTheLiteralLimit_InFilesBesideTheTests() {
    foreach (var file in Directory.EnumerateFiles(Path.Combine(_mini, "rust"), "*", SearchOption.AllDirectories))
      Scratch.Write(Path.Combine(this._root, KatRustCrate.Translation), Path.GetRelativePath(Path.Combine(_mini, "rust"), file), File.ReadAllBytes(file));
    var over = Hex(KatRustCrate.LiteralBytes + 1);
    var large = Vector(input: $$"""{"t":"bytes","v":"{{over}}"}""", expected: over);
    var keyed = Vector($$$"""[{"set":"key","value":{"t":"array","v":[{"t":"bytes","v":"{{{Hex(KatRustCrate.LiteralBytes + 2)}}}"}]}}]""");
    var algorithm = new KatAlgorithm("XorSum-0", [large, keyed]);
    KatRustCrate.Write(this._root, [(algorithm, large), (algorithm, keyed)]);
    var data = Path.Combine(this._root, "tests", KatRustCrate.DataFolder);
    Assert.That(Directory.EnumerateFiles(data).Select(Path.GetFileName).Order(StringComparer.Ordinal), Is.EqualTo(new[] { Data(KatRustCrate.LiteralBytes + 1), Data(KatRustCrate.LiteralBytes + 2) }.Select(Path.GetFileName).Order(StringComparer.Ordinal)), "the input and the answer share one file, an element of an array has its own");
    Assert.That(File.ReadAllBytes(Path.Combine(this._root, "tests", Data(KatRustCrate.LiteralBytes + 1))), Is.EqualTo(Convert.FromHexString(over)));
    var text = File.ReadAllText(Path.Combine(this._root, "tests", "kat.rs"));
    Assert.That(text.Split($"\"{Data(KatRustCrate.LiteralBytes + 1)}\"").Length - 1, Is.EqualTo(2), "the input and the answer are read from their file");
  }

  [Test]
  public void Data_OfAVectorAtTheLimit_IsNone_AndOfAnInstancesStep_ItsBytes() {
    var at = Hex(KatRustCrate.LiteralBytes);
    Assert.That(KatRustCrate.Data(Vector(input: $$"""{"t":"bytes","v":"{{at}}"}""", expected: at)), Is.Empty, "test design 2: on the limit");
    var instance = $$$"""{"t":"instance","file":"b.js","algorithm":"B","inverse":false,"steps":[{"set":"key","value":{"t":"bytes","v":"{{{Hex(KatRustCrate.LiteralBytes + 1)}}}"}}]}""";
    Assert.That(KatRustCrate.Data(Vector($$"""[{"set":"inner","value":{{instance}}}]""")).Select(bytes => bytes.Length), Is.EqualTo(new[] { KatRustCrate.LiteralBytes + 1 }));
  }

  [TestCase("""{"t":"number","v":256}""", "u8", "the number 256 is outside the range of u8 the translation takes")]
  [TestCase("""{"t":"number","v":-1}""", "u8", "the number -1 is outside the range of u8 the translation takes")]
  [TestCase("""{"t":"number","v":-129}""", "i8", "the number -129 is outside the range of i8 the translation takes")]
  [TestCase("""{"t":"number","v":1.5}""", "i32", "the number 1.5 is given where the translation takes an integer i32")]
  [TestCase("""{"t":"number","v":"NaN"}""", "i32", "the number NaN is given where the translation takes an integer i32")]
  [TestCase("""{"t":"number","v":"Infinity"}""", "i64", "the number Infinity is given where the translation takes an integer i64")]
  [TestCase("""{"t":"bigint","v":"18446744073709551616"}""", "u64", "the number 18446744073709551616 is outside the range of u64 the translation takes")]
  [TestCase("""{"t":"bytes","v":"0102"}""", "&[bool]", "the number 1 is given where the translation takes bool")]
  [TestCase("""{"t":"number","v":1}""", "bool", "a recorded value of the kind 'number' cannot be given as bool")]
  [TestCase("""{"t":"bool","v":true}""", "i32", "a recorded value of the kind 'bool' cannot be given as i32")]
  [TestCase("""{"t":"string","v":"x"}""", "&[u8]", "a recorded value of the kind 'string' cannot be given as [u8]")]
  [TestCase("""{"t":"string","v":"x"}""", "i32", "a recorded value of the kind 'string' cannot be given as i32")]
  [TestCase("""{"t":"null","v":null}""", "i32", "a recorded value of the kind 'null' cannot be given as i32")]
  [TestCase("""{"t":"undefined"}""", "i32", "a recorded value of the kind 'undefined' cannot be given as i32")]
  [TestCase("""{"t":"undefined"}""", "&[u8]", "a recorded value of the kind 'undefined' cannot be given as [u8]")]
  [TestCase("""{"t":"bytes","v":"01"}""", "Rc<dyn Key>", "a recorded value of the kind 'bytes' cannot be given as Rc<dyn Key>")]
  [TestCase("""{"t":"object","v":"X"}""", "i32", "a recorded value of the kind 'object' cannot be given as i32")]
  public void Value_ThatCannotBeOfTheType_IsRefused(string json, string type, string reason)
    => Assert.That(() => KatRustCrate.Value(Recorded(json), type), Throws.TypeOf<KatRustException>().With.Message.EqualTo(reason));

  [Test]
  public void Test_OfAValueThatCannotBeGiven_PanicsWithWhy() {
    var text = Body(Instance("    fn feed(&self, data: i32);\n\n    fn result(&self) -> Vec<u8>;"), Vector());
    Assert.That(text, Does.Contain("\"a recorded value of the kind 'bytes' cannot be given as i32\""));
  }

  // --- what cargo test reports ------------------------------------------------------------------

  private const string Report = """

    running 4 tests
    test kat_1 ... ok
    test kat_2 ... FAILED
    test kat_3 ... FAILED
    test kat_4 ... FAILED

    failures:

    ---- kat_2 stdout ----

    thread 'kat_2' (1732691) panicked at crate/src/xorsum.rs:26:9:
    boom
    note: run with `RUST_BACKTRACE=1` environment variable to display a backtrace

    ---- kat_3 stdout ----

    thread 'kat_3' panicked at tests/kat.rs:40:13:
    first differing byte at 0: expected 0x01, got 0x00 (1 bytes expected, 1 given)
    second line


    failures:
        kat_2
        kat_3
        kat_4

    test result: FAILED. 1 passed; 3 failed; 0 ignored; 0 measured; 0 filtered out; finished in 0.00s

    """;

  [Test]
  public void CargoTest_IsReadAsAPassAFailureAPanicAndAFailureWithoutAMessage() {
    var outcomes = KatRustCrate.ReadTests(Report.ReplaceLineEndings("\r\n"));
    Assert.That(outcomes, Is.EqualTo(new Dictionary<string, KatRustOutcome> {
      ["kat_1"] = new(true, ""),
      ["kat_2"] = new(false, "the translation panicked: boom"),
      ["kat_3"] = new(false, "first differing byte at 0: expected 0x01, got 0x00 (1 bytes expected, 1 given)"),
      ["kat_4"] = new(false, "failed without a message")
    }));
    Assert.That(KatRustCrate.ReadTests("error[E0425]: cannot find value `x`\n"), Is.Empty, "a build that failed ran no test");
  }

  /// <summary>#1437: harness panic origins with slashes, backslashes or absolute paths stay distinct from translated panics.</summary>
  [TestCase("tests/kat.rs:40:13", "mismatch", "mismatch")]
  [TestCase(@"tests\kat.rs:40:13", "mismatch", "mismatch")]
  [TestCase("/tmp/work/tests/kat.rs:40:13", "mismatch", "mismatch")]
  [TestCase(@"C:\work\tests\kat.rs:40:13", "mismatch", "mismatch")]
  [TestCase("crate/src/xorsum.rs:26:9", "boom", "the translation panicked: boom")]
  [TestCase(@"crate\src\xorsum.rs:26:9", "boom", "the translation panicked: boom")]
  public void CargoTest_ClassifiesPanicOriginsAcrossHosts(string origin, string detail, string expected) {
    var output = $"running 1 test\ntest kat_1 ... FAILED\n\nfailures:\n\n---- kat_1 stdout ----\nthread 'kat_1' panicked at {origin}:\n{detail}\n";
    var outcomes = KatRustCrate.ReadTests(output);
    Assert.That(outcomes["kat_1"], Is.EqualTo(new KatRustOutcome(false, expected)));
  }

  [TestCase("   Compiling k v0.1.0\nerror[E0425]: cannot find value `x` in this scope\n --> src/m.rs:1:1\nerror: could not compile `k` (lib) due to 1 previous error\n", "E0425: cannot find value `x` in this scope")]
  [TestCase("error: failed to parse manifest at `/w/Cargo.toml`\r\n", "failed to parse manifest at `/w/Cargo.toml`")]
  [TestCase("error: could not compile `k` (lib) due to 1 previous error\n", "could not compile `k` (lib) due to 1 previous error")]
  [TestCase("error: test failed, to rerun pass `--test kat`\nerror: aborting due to 2 previous errors\nerror: 1 target failed:\nerror: the real one\n", "the real one")]
  [TestCase("\n   something odd\n", "something odd")]
  [TestCase("", "no output")]
  public void FirstError_IsTheCompilersFirst_NotCargosSummary(string text, string error) => Assert.That(KatRustCrate.FirstError(text), Is.EqualTo(error));

  // --- the harness ------------------------------------------------------------------------------

  /// <summary>Stands in for polypiler, which writes the stand-in crate, and cargo, which answers as it is told.</summary>
  private sealed class FakeCargo(bool writeCrate = true) : IProcessRunner {

    public List<IReadOnlyList<string>> Calls { get; } = [];

    public ProcessResult Test { get; set; } = new(0, "", "", false);

    public ProcessResult Clippy { get; set; } = new(0, "", "", false);

    public ProcessResult Fmt { get; set; } = new(0, "", "", false);

    /// <summary>A file of module state the translation also writes, where it is set.</summary>
    public string? State { get; set; }

    public ProcessResult Run(IReadOnlyList<string> argv, TimeSpan timeout) {
      this.Calls.Add(argv);
      if (!argv.Contains("translate"))
        return argv[1] switch { "clippy" => this.Clippy, "fmt" => this.Fmt, _ => this.Test };

      var output = argv[argv.ToList().IndexOf("--output") + 1];
      if (writeCrate)
        foreach (var file in Directory.EnumerateFiles(Path.Combine(_mini, "rust"), "*", SearchOption.AllDirectories))
          Scratch.Write(output, Path.GetRelativePath(Path.Combine(_mini, "rust"), file), File.ReadAllBytes(file));
      if (this.State is { } state)
        Scratch.Write(output, Path.Combine("src", "state.rs"), System.Text.Encoding.UTF8.GetBytes(state));
      return new(0, "", "", false);
    }

  }

  private KatTargetResult Check(FakeCargo runner)
    => new KatHarness(runner, ["polypiler"], _mini, Path.Combine(_mini, "goldens"), Path.Combine(this._root, "work")).Check("checksum/xorsum.js", [KatTarget.Rust]).Targets[0];

  /// <summary>
  /// A translation with module state every thread shares - a static behind a Mutex, an atomic, a LazyLock - runs its vectors
  /// one after the other, as node does (#2811); a table of constants shares nothing a vector writes.
  /// </summary>
  [TestCase("static A2_BUF: Mutex<[u32; 256]> = Mutex::new([0; 256]);\n", true)]
  [TestCase("pub static MASK64: AtomicU64 = AtomicU64::new(1);\n", true)]
  [TestCase("static T: LazyLock<Mutex<Vec<i16>>> = LazyLock::new(|| Mutex::new(Vec::new()));\n", true)]
  [TestCase("static KECCAK_RC: [u64; 2] = [1, 2];\nthread_local! {\n    static S: RefCell<i32> = const { RefCell::new(0) };\n}\n", false)]
  public void Harness_RunsTheVectorsOfSharedStateOneAfterTheOther(string state, bool serial) {
    var runner = new FakeCargo { Test = new(0, "test kat_1 ... ok\ntest kat_2 ... ok\n", "", false), State = state };
    this.Check(runner);
    Assert.That(runner.Calls[1].Contains("--test-threads=1"), Is.EqualTo(serial));
  }

  [Test]
  public void Harness_TranslatesIntoTheCrateFolder_RunsCargoOffline_AndCountsEveryVector() {
    var runner = new FakeCargo { Test = new(101, "test kat_1 ... ok\ntest kat_2 ... FAILED\n", "", false) };
    var result = this.Check(runner);
    var folder = Path.Combine(this._root, "work", "checksum", "xorsum", "rust");
    Assert.That(runner.Calls[0].Skip(5), Is.EqualTo(new[] { "--to", "rust", "--output", Path.Combine(folder, "crate") }));
    Assert.That(runner.Calls[1], Is.EqualTo(new[] { "cargo", "test", "--offline", "--no-fail-fast", "--manifest-path", Path.Combine(folder, "Cargo.toml"), "--test", "kat" }));
    Assert.That((result.Stage, result.Reason, result.Passed, result.AllPassed), Is.EqualTo((KatStage.Ran, (string?)null, 1, false)));
    Assert.That(result.Failures, Is.EqualTo(new[] { "XorSum-0 #2: failed without a message", "XorSum-7 #1: did not run" }));
    Assert.That(File.Exists(Path.Combine(folder, "tests", "kat.rs")), Is.True);
  }

  [Test]
  public void Harness_OfACrateThatDoesNotBuild_NamesTheFirstError_OrTheTimeout() {
    var failed = this.Check(new FakeCargo { Test = new(101, "", "error[E0308]: mismatched types\nerror: could not compile `xorsum`\n", false) });
    Assert.That((failed.Stage, failed.Reason, failed.AllPassed), Is.EqualTo((KatStage.BuildFailed, (string?)"E0308: mismatched types", false)));
    var late = this.Check(new FakeCargo { Test = new(-1, "", "", true) });
    Assert.That((late.Stage, late.Reason), Is.EqualTo((KatStage.BuildFailed, (string?)"the build and the tests timed out")));
  }

  [Test]
  public void Harness_OfATranslationTheTestsCannotReach_IsTranslatedAndNotRun() {
    var runner = new FakeCargo(writeCrate: false);
    var result = this.Check(runner);
    Assert.That((result.Stage, result.AllPassed), Is.EqualTo((KatStage.Translated, false)));
    Assert.That(result.Reason, Does.StartWith("the tests cannot reach the translation: ").And.Contain("Cargo.toml"));
    Assert.That(runner.Calls, Has.Count.EqualTo(1), "cargo does not run");
  }

  private const string Passing = "test kat_1 ... ok\ntest kat_2 ... ok\ntest kat_3 ... ok\n";

  /// <summary>A line of Cargo's JSON messages: a diagnostic of a lint at a line of a file, or with no span.</summary>
  private static string Message(string? lint, string? file = "src/xorsum.rs", int line = 4, bool primary = true) {
    var code = lint is null ? "null" : $"{{\"code\":\"{lint}\",\"explanation\":null}}";
    var spans = file is null ? "" : $"{{\"file_name\":\"{file}\",\"is_primary\":{(primary ? "true" : "false")},\"line_start\":{line},\"line_end\":{line}}}";
    return $"{{\"reason\":\"compiler-message\",\"message\":{{\"code\":{code},\"level\":\"error\",\"message\":\"m\",\"spans\":[{spans}]}}}}";
  }

  /// <summary>
  /// A crate that passes every vector is checked by clippy, every warning an error, and by rustfmt, on the translation
  /// alone (#2897); a clean one adds nothing to its line.
  /// </summary>
  [Test]
  public void Harness_OfACrateThatPassesEveryVector_RunsClippyAndFmtOnTheTranslation() {
    var runner = new FakeCargo { Test = new(0, Passing, "", false) };
    var result = this.Check(runner);
    var folder = Path.Combine(this._root, "work", "checksum", "xorsum", "rust");
    var manifest = Path.Combine(folder, "crate", "Cargo.toml");
    Assert.That(runner.Calls[2], Is.EqualTo(new[] {
      "cargo", "clippy", "--offline", "--quiet", "--message-format", "json", "--manifest-path", manifest, "--target-dir", Path.Combine(folder, "target"), "--", "-D", "warnings"
    }));
    Assert.That(runner.Calls[3], Is.EqualTo(new[] { "cargo", "fmt", "--check", "--manifest-path", manifest }));
    Assert.That((result.AllPassed, result.Lint, KatReport.Status(result)), Is.EqualTo((true, (string?)null, "3 / 3 pass")));
  }

  /// <summary>The line of a crate that passes every vector names the first clippy finding and the first fmt hunk (#2897).</summary>
  [Test]
  public void Harness_OfACrateWithFindings_NamesThemInItsLine() {
    var runner = new FakeCargo {
      Test = new(0, Passing, "", false),
      Clippy = new(101, Message("clippy::needless_borrow") + "\n" + Message(null, null) + "\n", "", false),
      Fmt = new(1, "Diff in /w/crate/src/xorsum.rs:12:\n-    a\n+    b\n", "", false)
    };
    var result = this.Check(runner);
    Assert.That((result.AllPassed, KatReport.Status(result)),
      Is.EqualTo((true, "3 / 3 pass; clippy: 1 finding, first clippy::needless_borrow at xorsum.rs:4; fmt: 1 hunk, first at xorsum.rs:12")));
  }

  /// <summary>A crate with a vector that fails, or one that does not build, is not linted: its line names the failure.</summary>
  [Test]
  public void Harness_OfACrateWithAFailingVector_RunsNoLinter() {
    var runner = new FakeCargo { Test = new(101, "test kat_1 ... ok\ntest kat_2 ... FAILED\ntest kat_3 ... ok\n", "", false), Clippy = new(101, Message("unused_variables") + "\n", "", false) };
    var result = this.Check(runner);
    Assert.That((runner.Calls.Count, result.Lint), Is.EqualTo((2, (string?)null)));
  }

  /// <summary>
  /// What clippy's JSON messages and rustfmt's diff hold (#2897): each finding by its lint and where it is once, Cargo's
  /// summaries and other messages not, each hunk of the diff; a finding without a primary span by its lint alone.
  /// </summary>
  [TestCase(new string[0], "", null)]
  [TestCase(new[] { "not json", "{\"reason\":\"build-finished\",\"success\":false}", "{broken" }, "", null)]
  [TestCase(new[] { "{\"reason\":\"compiler-message\"}", "{\"reason\":\"compiler-message\",\"message\":{\"code\":{}}}" }, "", null)]
  [TestCase(new[] { "S:clippy::if_same_then_else" }, "", "clippy: 1 finding, first clippy::if_same_then_else at xorsum.rs:4")]
  [TestCase(new[] { "S:unused_variables", "S:unused_variables", "S:clippy::needless_borrow" }, "", "clippy: 2 findings, first unused_variables at xorsum.rs:4")]
  [TestCase(new[] { "N:clippy::useless_vec" }, "", "clippy: 1 finding, first clippy::useless_vec")]
  [TestCase(new[] { "P:clippy::useless_vec" }, "", "clippy: 1 finding, first clippy::useless_vec")]
  [TestCase(new string[0], "Diff in /a/src/x.rs:3:\n Diff in /a/src/x.rs:9:\nDiff in /a/src/y.rs:7:\n", "fmt: 2 hunks, first at x.rs:3")]
  [TestCase(new[] { "S:clippy::manual_range_contains" }, "Diff in /a/src/x.rs:3:\n", "clippy: 1 finding, first clippy::manual_range_contains at xorsum.rs:4; fmt: 1 hunk, first at x.rs:3")]
  public void Lint_NamesEachFindingOnce_AndEachHunk(string[] lines, string fmt, string? expected) {
    var messages = lines.Select(line => line.Length > 2 && line[1] == ':' ? line[0] switch {
      'S' => Message(line[2..]),
      'N' => Message(line[2..], null),
      _ => Message(line[2..], primary: false)
    } : line);
    Assert.That(KatRustCrate.Lint(new(101, string.Join("\n", messages), "", false), new(1, fmt, "", false)), Is.EqualTo(expected));
  }

  /// <summary>A linter that runs out of time says so, whatever it wrote before.</summary>
  [TestCase(true, false, "clippy: timed out")]
  [TestCase(false, true, "fmt: timed out")]
  [TestCase(true, true, "clippy: timed out; fmt: timed out")]
  public void Lint_OfALinterThatTimesOut_SaysSo(bool clippy, bool fmt, string expected)
    => Assert.That(KatRustCrate.Lint(new(-1, clippy ? Message("unused_variables") : "", "", clippy), new(-1, "", "", fmt)), Is.EqualTo(expected));

}
