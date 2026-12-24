namespace BlitzPdf;

/// <summary>Library information (version, producer string in PDF metadata).</summary>
public static class BlitzPdfInfo
{
    /// <summary>Library version from the assembly metadata.</summary>
    public static string Version { get; } =
        typeof(BlitzPdfInfo).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>Value for <c>/Producer</c> in the PDF <c>/Info</c> dictionary.</summary>
    public static string Producer => $"BlitzPdf {Version}";
}
