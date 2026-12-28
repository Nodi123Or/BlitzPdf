namespace BlitzPdf;

/// <summary>
/// A character that no font of the document has, neither the font of the text nor a fallback font: it is drawn as an
/// empty box (see <see cref="PdfDocument.MissingCharacters"/>).
/// </summary>
/// <param name="CodePoint">Unicode code point.</param>
/// <param name="FontFamily">Family of the font that the text asked for.</param>
public sealed record MissingCharacter(int CodePoint, string FontFamily)
{
    /// <summary>The character as text.</summary>
    public string Text => char.ConvertFromUtf32(CodePoint is >= 0xD800 and <= 0xDFFF ? 0xFFFD : CodePoint);

    /// <inheritdoc/>
    public override string ToString() => $"U+{CodePoint:X4} '{Text}' ({FontFamily})";
}
