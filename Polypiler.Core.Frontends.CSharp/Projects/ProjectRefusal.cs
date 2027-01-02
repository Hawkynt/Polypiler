using System;
using System.Xml;
using System.Xml.Linq;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>Why a project is not read: nothing of it is taken over once this is thrown.</summary>
/// <param name="diagnostic">The refusal, at its place in the project file.</param>
internal sealed class ProjectRefusal(Diagnostic diagnostic) : Exception(diagnostic.Message) {

  /// <summary>The refusal, at its place in the project file.</summary>
  public Diagnostic Diagnostic { get; } = diagnostic;

  /// <summary>Something a project says that this reader does not know.</summary>
  /// <param name="message">What it is.</param>
  /// <param name="file">The project file.</param>
  /// <param name="node">The element or attribute it stands in.</param>
  public static ProjectRefusal NotUnderstood(string message, string file, XObject? node = null) => At(CSharpProject.NotUnderstoodDescriptor, $"not understood in a C# project: {message}", file, node);

  /// <summary>A file a project needs and that is not there, or a project without files.</summary>
  /// <param name="message">What is missing.</param>
  /// <param name="file">The project file that names it.</param>
  /// <param name="node">The element or attribute that names it.</param>
  public static ProjectRefusal Missing(string message, string file, XObject? node = null) => At(CSharpProject.MissingDescriptor, message, file, node);

  private static ProjectRefusal At(DiagnosticDescriptor descriptor, string message, string file, IXmlLineInfo? place)
    => new(descriptor.At(message, file, place?.LineNumber ?? 0, place?.LinePosition ?? 0));

}
