using System.Globalization;

namespace Polypiler.Core.DataFlow;

/// <summary>
/// A value of a <see cref="DirFunction"/>: a parameter of a block, a constant or the result of an
/// instruction. It is a number within its function (ADR 0100) and means nothing in another one.
/// </summary>
/// <param name="Index">The number of the value within its function.</param>
public readonly record struct DirValue(int Index) {

  /// <summary>The value as a number, for example <c>v3</c>.</summary>
  /// <returns>The text.</returns>
  public override string ToString() => "v" + this.Index.ToString(CultureInfo.InvariantCulture);

}

/// <summary>A block of a <see cref="DirFunction"/>: a number within its function, as a <see cref="DirValue"/> is.</summary>
/// <param name="Index">The number of the block within its function; the entry block is 0.</param>
public readonly record struct DirBlock(int Index) {

  /// <summary>The block as a number, for example <c>b2</c>.</summary>
  /// <returns>The text.</returns>
  public override string ToString() => "b" + this.Index.ToString(CultureInfo.InvariantCulture);

}

/// <summary>What defines a value.</summary>
public enum DirValueKind {

  /// <summary>A parameter of a block; those of the entry block are the parameters of the function.</summary>
  Parameter,

  /// <summary>A constant: a value of the function usable in every block, written inline in the text.</summary>
  Constant,

  /// <summary>The result of an instruction; an instruction of type <c>void</c> has one too, which nothing reads.</summary>
  Instruction

}

/// <summary>An edge into a block: the block whose terminator holds it, and its position among that terminator's edges.</summary>
/// <param name="Block">The block whose terminator holds the edge.</param>
/// <param name="Edge">The index of the edge in <see cref="DirTerminator.Edges"/> of that terminator.</param>
public readonly record struct DirPredecessor(DirBlock Block, int Edge);
