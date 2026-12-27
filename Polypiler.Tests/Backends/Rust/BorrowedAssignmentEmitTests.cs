using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A variable given a value that borrows what it holds - <c>node = node.left</c>, <c>temp = [SBOX[temp[1]], ..]</c> -
/// binds the value first: the borrow would live to the end of the statement that assigns the variable (E0506;
/// compression/huffman.js, block/darkcrypt-rijndael256.js).
/// </summary>
[TestFixture]
public sealed class BorrowedAssignmentEmitTests {

  private static string Emitted(string source) => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("walk.mjs", source).Module!));

  private const string Tree = """
    class Node {
      /** @param {int32} value */
      constructor(value) {
        /** @type {int32} */
        this.value = value;
        /** @type {Node|null} */
        this.left = null;
      }
    }
    /** @param {int32} n @returns {int32} */
    export function depth(n) {
      const root = new Node(1);
      root.left = new Node(2);
      root.left.left = new Node(n);
      /** @type {Node|null} */
      let node = root;
      /** @type {int32} */
      let sum = 0;
      while (node !== null) {
        sum += node.value;
        node = node.left;
      }
      return sum;
    }
    """;

  [Test]
  public void AnObjectGivenItsOwnField_BindsTheFieldFirst() {
    var text = Emitted(Tree);
    Assert.That(text, Does.Match(@"let next\d* = [^;]*\.left\.borrow\(\)\.clone\(\);\s*node = next\d*;"), text);
  }

  /// <summary>A value that does not read the variable is assigned as it is.</summary>
  [Test]
  public void AnObjectGivenAnotherObjectsField_IsAssignedAsItIs() {
    var text = Emitted(Tree.Replace("node = node.left;", "node = root.left; break;"));
    Assert.That(text, Does.Not.Contain("let next"), text);
  }

  private const string Rows = """
    /** @type {uint8[]} */
    const SBOX = [3, 1, 2, 0];
    /** @param {int32} k @returns {int32} */
    export function run(k) {
      /** @type {uint8[][]} */
      const w = new Array(4);
      for (let i = 0; i < 2; i++) {
        /** @type {uint8[]} */
        const word = [k & 3, (k + 1) & 3];
        w[i] = word;
      }
      for (let i = 2; i < 4; i++) {
        /** @type {uint8[]} */
        let temp = w[i - 1].slice();
        if (i % 2 === 0) {
          temp = [SBOX[temp[1]], SBOX[temp[0]]];
          temp[0] = temp[0] ^ 1;
        }
        w[i] = temp;
      }
      return w[3][0] + w[2][1];
    }
    """;

  [Test]
  public void ASharedListGivenAValueThatReadsIt_BindsTheValueFirst() {
    var text = Emitted(Rows);
    Assert.That(text, Does.Match(@"let next\d* = Some\(Rc::new").And.Match(@"temp = next\d*;"), text);
  }

}
