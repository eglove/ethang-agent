namespace eThangAgent.LlamaCpp.ACL;

/// <summary>The quantization a GGUF file's name states.
///     <para>A NAME THAT STATES NO KNOWN QUANTIZATION REPORTS <see cref="Unknown"/> rather than a
///     guess: the label is what a picker shows, and a wrong one would tell the user a model is
///     smaller or larger than it is.</para></summary>
public static class ModelQuant
{
  /// <summary>The label reported when a file name states no known quantization.</summary>
  public const string Unknown = "unknown";

  /// <summary>Every quantization label this build recognises, longest first so that a longer
  ///     label is matched before a shorter one it contains.</summary>
  private static readonly string[] Known =
  [
      .. new[]
      {
          "IQ1_S", "IQ1_M", "IQ2_XXS", "IQ2_XS", "IQ2_S", "IQ2_M",
          "IQ3_XXS", "IQ3_XS", "IQ3_S", "IQ3_M", "IQ4_XS", "IQ4_NL",
          "Q2_K_S", "Q2_K", "Q3_K_S", "Q3_K_M", "Q3_K_L", "Q3_K",
          "Q4_K_S", "Q4_K_M", "Q4_K", "Q4_0", "Q4_1",
          "Q5_K_S", "Q5_K_M", "Q5_K", "Q5_0", "Q5_1",
          "Q6_K", "Q8_0", "F16", "BF16", "F32",
      }.OrderByDescending(label => label.Length),
  ];

  /// <summary>The quantization <paramref name="fileName"/> states, or <see cref="Unknown"/>
  ///     when it states none.</summary>
  /// <param name="fileName">A file name or path, with or without its extension.</param>
  public static string Of(string? fileName)
  {
    if (string.IsNullOrWhiteSpace(fileName))
    {
      return Unknown;
    }

    string stem = Path.GetFileNameWithoutExtension(fileName).ToUpperInvariant();
    return Known.FirstOrDefault(label => ContainsToken(stem, label)) ?? Unknown;
  }

  /// <summary>True when <paramref name="label"/> appears in <paramref name="stem"/> bounded by
  ///     characters that cannot continue a quantization label, so 'Q4_K' does not match inside
  ///     'Q4_K_ML'.</summary>
  /// <param name="stem">The upper-cased file name without its extension.</param>
  /// <param name="label">The quantization label to look for.</param>
  private static bool ContainsToken(string stem, string label)
  {
    int from = 0;
    while (true)
    {
      int index = stem.IndexOf(label, from, StringComparison.Ordinal);
      if (index < 0)
      {
        return false;
      }

      bool startsClean = index == 0 || !IsTokenCharacter(stem[index - 1]);
      int end = index + label.Length;
      bool endsClean = end == stem.Length || !IsTokenCharacter(stem[end]);
      if (startsClean && endsClean)
      {
        return true;
      }

      from = index + 1;
    }
  }

  /// <summary>True when <paramref name="character"/> can be part of a quantization label: a
  ///     letter, a digit, or the underscore a label like Q4_K_M contains.</summary>
  /// <param name="character">The character to check.</param>
  private static bool IsTokenCharacter(char character)
      => char.IsAsciiLetterOrDigit(character) || character == '_';
}
