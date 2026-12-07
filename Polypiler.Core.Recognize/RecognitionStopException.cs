using System;

namespace Polypiler.Core.Recognize;

/// <summary>
/// Thrown by a host's prover to stop the compilation instead of refusing a candidate, such as a proof
/// that ran out of time. The pipeline lets it through; every other exception out of the check of a rule
/// is an internal error of that rule, reported and refused (#1998).
/// </summary>
/// <param name="message">Why the compilation stops.</param>
public abstract class RecognitionStopException(string message) : Exception(message);
