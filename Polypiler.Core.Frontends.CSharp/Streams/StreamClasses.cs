using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using RoslynSeverity = Microsoft.CodeAnalysis.DiagnosticSeverity;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>System.IO.Stream</c> and <c>MemoryStream</c> as classes of the module (#3950). No target has the
/// streams of .NET, so a source that names them is compiled again with both declared in C#, as one array of
/// bytes in memory with a length and a position, which is lowered like any class of the source. What the
/// classes do not have - a class derived from <c>Stream</c>, an asynchronous member, a <c>BinaryReader</c>
/// over one - does not compile against them, and is refused as a use of the class of .NET.
/// </summary>
internal static class StreamClasses {

  /// <summary>The path of the tree that declares the classes, which no diagnostic names.</summary>
  private const string Path = "System.IO.MemoryStream.cs";

  /// <summary>
  /// The classes, with the names, the parameters and the order of checks of .NET. An array handed to a
  /// constructor is the stream's own, as in .NET. Nothing is closed: <c>Dispose</c> has nothing to free.
  /// </summary>
  private const string Source = """
    using System;

    namespace System.IO;

    public enum SeekOrigin { Begin, Current, End }

    public class Stream : IDisposable {
      internal byte[] _data;
      internal int _length;
      internal int _position;
      internal readonly bool _isFixed;
      internal readonly bool _isReadOnly;

      internal Stream(byte[] data, int length, bool isFixed, bool isReadOnly) {
        this._data = data;
        this._length = length;
        this._isFixed = isFixed;
        this._isReadOnly = isReadOnly;
      }

      public bool CanRead => true;

      public bool CanSeek => true;

      public bool CanWrite => !this._isReadOnly;

      public long Length => this._length;

      public long Position {
        get => this._position;
        set {
          if (value < 0 || value > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(value));

          this._position = (int)value;
        }
      }

      public int ReadByte() => this._position < this._length ? this._data[this._position++] : -1;

      public int Read(Span<byte> buffer) {
        var count = Math.Min(buffer.Length, this._length - this._position);
        if (count <= 0)
          return 0;

        this._data.AsSpan(this._position, count).CopyTo(buffer);
        this._position += count;
        return count;
      }

      public int Read(byte[] buffer, int offset, int count) => this.Read(buffer.AsSpan(offset, count));

      public void ReadExactly(Span<byte> buffer) {
        if (this.Read(buffer) < buffer.Length)
          throw new EndOfStreamException();
      }

      public void ReadExactly(byte[] buffer, int offset, int count) => this.ReadExactly(buffer.AsSpan(offset, count));

      public int ReadAtLeast(Span<byte> buffer, int minimumBytes, bool throwOnEndOfStream = true) {
        if (minimumBytes < 0 || minimumBytes > buffer.Length)
          throw new ArgumentOutOfRangeException(nameof(minimumBytes));

        var count = minimumBytes == 0 ? 0 : this.Read(buffer);
        if (count < minimumBytes && throwOnEndOfStream)
          throw new EndOfStreamException();

        return count;
      }

      private void Reserve(int count) {
        if (this._isReadOnly)
          throw new NotSupportedException("Stream does not support writing.");
        if (count > int.MaxValue - this._position)
          throw new NotSupportedException("Stream was too long.");

        var end = this._position + count;
        if (end > this._data.Length)
          this.Grow(end);
        if (this._position > this._length)
          this._data.AsSpan(this._length, this._position - this._length).Clear();
        if (end > this._length)
          this._length = end;
      }

      private void Grow(int length) {
        if (this._isFixed)
          throw new NotSupportedException("Memory stream is not expandable.");

        var capacity = this._data.Length < 1073741796 ? this._data.Length * 2 : 2147483591;
        var data = new byte[Math.Max(length, Math.Max(256, capacity))];
        this._data.AsSpan(0, this._length).CopyTo(data);
        this._data = data;
      }

      public void WriteByte(byte value) {
        this.Reserve(1);
        this._data[this._position++] = value;
      }

      public void Write(ReadOnlySpan<byte> buffer) {
        this.Reserve(buffer.Length);
        buffer.CopyTo(this._data.AsSpan(this._position));
        this._position += buffer.Length;
      }

      public void Write(byte[] buffer, int offset, int count) => this.Write(new ReadOnlySpan<byte>(buffer, offset, count));

      public long Seek(long offset, SeekOrigin origin) {
        var start = origin switch {
          SeekOrigin.Begin => 0,
          SeekOrigin.Current => this._position,
          SeekOrigin.End => this._length,
          _ => throw new ArgumentException("Invalid seek origin.")
        };
        if (offset > int.MaxValue - start)
          throw new ArgumentOutOfRangeException(nameof(offset));
        if (offset < -start)
          throw new NotSupportedException("An attempt was made to move the position before the beginning of the stream.");

        this._position = start + (int)offset;
        return this._position;
      }

      public void SetLength(long value) {
        if (value < 0 || value > int.MaxValue)
          throw new ArgumentOutOfRangeException(nameof(value));
        if (this._isReadOnly)
          throw new NotSupportedException("Stream does not support writing.");

        var length = (int)value;
        if (length > this._data.Length)
          this.Grow(length);
        if (length > this._length)
          this._data.AsSpan(this._length, length - this._length).Clear();

        this._length = length;
        if (this._position > length)
          this._position = length;
      }

      public void CopyTo(Stream destination) {
        if (destination._isReadOnly)
          throw new NotSupportedException("Stream does not support writing.");

        var start = this._position;
        var count = this._length - start;
        if (count <= 0)
          return;

        this._position = this._length;
        destination.Write(new ReadOnlySpan<byte>(this._data, start, count));
      }

      public void CopyTo(Stream destination, int bufferSize) {
        if (bufferSize <= 0)
          throw new ArgumentOutOfRangeException(nameof(bufferSize));

        this.CopyTo(destination);
      }

      public void Flush() { }

      public void Close() { }

      public void Dispose() { }
    }

    public sealed class MemoryStream : Stream {
      public MemoryStream() : base([], 0, false, false) { }

      public MemoryStream(int capacity) : this() { }

      public MemoryStream(byte[] buffer) : base(buffer, buffer.Length, true, false) { }

      public MemoryStream(byte[] buffer, bool writable) : base(buffer, buffer.Length, true, !writable) { }

      public byte[] ToArray() => this._data.AsSpan(0, this._length).ToArray();

      public void WriteTo(Stream stream) => stream.Write(new ReadOnlySpan<byte>(this._data, 0, this._length));
    }
    """;

  /// <summary>Whether a type is one of the classes, of .NET or of the module.</summary>
  public static bool IsStream(ITypeSymbol? type) => type is { Name: "Stream" or "MemoryStream" } && type.ContainingNamespace.ToDisplayString() == "System.IO";

  /// <summary>Whether a syntax node stands in the tree that declares the classes.</summary>
  public static bool Declares(SyntaxNode node) => node.SyntaxTree.FilePath == Path;

  /// <summary>Whether a constructor is the one that takes a capacity, which is there for the compiler alone: many targets tell constructors apart by their number of parameters.</summary>
  public static bool TakesCapacity(ConstructorDeclarationSyntax constructor)
    => Declares(constructor) && constructor.ParameterList.Parameters is [{ Type: PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.IntKeyword } }];

  /// <summary>
  /// The compilation with the classes its source needs declared, or the same where it names no stream, only
  /// collects output in one, which is a list of bytes, or needs what the classes do not have.
  /// </summary>
  public static CSharpCompilation Of(CSharpCompilation compilation) {
    if (!compilation.SyntaxTrees.Any(tree => tree.ToString().Contains("Stream", StringComparison.Ordinal) && NeedsClasses(compilation.GetSemanticModel(tree))))
      return compilation;

    var tree = CSharpSyntaxTree.ParseText(Source, (CSharpParseOptions)compilation.SyntaxTrees[0].Options, Path);
    var declared = compilation.AddSyntaxTrees(tree);
    return declared.GetDiagnostics().Any(diagnostic => diagnostic.Severity == RoslynSeverity.Error && !CSharpFrontend.IsGeneratedPart(diagnostic))
      ? compilation
      : compilation.AddSyntaxTrees(tree.WithRootAndOptions(Used(declared, tree), tree.Options));
  }

  /// <summary>Whether a file does with a stream what a list of bytes does not: names <c>Stream</c>, reads, moves the position, starts from an array, holds <c>null</c>.</summary>
  private static bool NeedsClasses(SemanticModel model) => model.SyntaxTree.GetRoot().DescendantNodes().OfType<ExpressionSyntax>().Any(node => node switch {
    LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NullLiteralExpression or (int)SyntaxKind.DefaultLiteralExpression } => IsStream(model.GetTypeInfo(node).ConvertedType),
    NullableTypeSyntax optional => IsStream(model.GetTypeInfo(optional.ElementType).Type),
    BaseObjectCreationExpressionSyntax => model.GetSymbolInfo(node).Symbol is IMethodSymbol { Parameters: [{ Type: IArrayTypeSymbol }, ..] } made && IsStream(made.ContainingType),
    SimpleNameSyntax name => model.GetSymbolInfo(name).Symbol switch {
      INamedTypeSymbol type => type.Name == "Stream" && IsStream(type),
      IPropertySymbol { Name: "Position" } property => IsStream(property.ContainingType) && IsWritten(name),
      IPropertySymbol { Name: not "Length" } or IMethodSymbol { MethodKind: MethodKind.Ordinary, Name: not ("Write" or "WriteByte" or "WriteTo" or "ToArray" or "Flush" or "Close" or "Dispose") } => IsStream(model.GetSymbolInfo(name).Symbol!.ContainingType),
      _ => false
    },
    _ => false
  });

  /// <summary>Whether a member named in an access is assigned or stepped.</summary>
  private static bool IsWritten(SimpleNameSyntax name) {
    var access = name.Parent is MemberAccessExpressionSyntax member ? member : (ExpressionSyntax)name;
    return access.Parent switch {
      AssignmentExpressionSyntax assignment => assignment.Left == access,
      PrefixUnaryExpressionSyntax step => step.Kind() is SyntaxKind.PreIncrementExpression or SyntaxKind.PreDecrementExpression,
      PostfixUnaryExpressionSyntax step => step.Kind() is SyntaxKind.PostIncrementExpression or SyntaxKind.PostDecrementExpression,
      ArgumentSyntax => access.Parent.Parent is TupleExpressionSyntax { Parent: AssignmentExpressionSyntax pair } tuple && pair.Left == tuple,
      _ => false
    };
  }

  /// <summary>
  /// The declarations without the members nothing uses. A caller outside the module can always make a
  /// stream, fill it, set its position and take its bytes; one over an array, which not every target can
  /// share with a caller, is there where the source makes one.
  /// </summary>
  private static SyntaxNode Used(CSharpCompilation compilation, SyntaxTree tree) {
    var root = tree.GetRoot();
    var own = compilation.GetSemanticModel(tree);
    var members = root.DescendantNodes().Where(node => node is BaseMethodDeclarationSyntax or PropertyDeclarationSyntax or EnumDeclarationSyntax)
      .ToDictionary(node => own.GetDeclaredSymbol(node)!, node => node, SymbolEqualityComparer.Default);
    var used = new HashSet<SyntaxNode>();
    var open = new Stack<SyntaxNode>(members.Values.Where(member => member is ConstructorDeclarationSyntax { ParameterList.Parameters: [] } or PropertyDeclarationSyntax { Identifier.Text: "Position" }
      or MethodDeclarationSyntax { Identifier.Text: "ToArray" or "Dispose" } or MethodDeclarationSyntax { Identifier.Text: "Write", ParameterList.Parameters: [_] }));
    foreach (var member in open)
      used.Add(member);

    foreach (var file in compilation.SyntaxTrees.Where(file => file != tree))
      Follow(compilation.GetSemanticModel(file), file.GetRoot());
    while (open.TryPop(out var member))
      Follow(own, member);

    return root.RemoveNodes(members.Values.Where(member => !used.Contains(member)), SyntaxRemoveOptions.KeepNoTrivia)!;

    void Follow(SemanticModel model, SyntaxNode node) {
      foreach (var symbol in node.DescendantNodes().Where(inner => inner is SimpleNameSyntax or BaseObjectCreationExpressionSyntax or ConstructorInitializerSyntax).Select(inner => model.GetSymbolInfo(inner).Symbol))
        if (symbol is not null && members.TryGetValue(symbol.OriginalDefinition, out var member) && used.Add(member))
          open.Push(member);
    }
  }

}
