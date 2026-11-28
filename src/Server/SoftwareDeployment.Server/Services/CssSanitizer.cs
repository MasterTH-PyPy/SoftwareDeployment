using System.Text.RegularExpressions;

namespace SoftwareDeployment.Server.Services;

/// <summary>
/// Reduces admin-provided custom CSS to styling only. CSS never needs the
/// '&lt;' character, so stripping it reliably prevents a "&lt;/style&gt;" breakout
/// into HTML/script, and a few dangerous constructs are neutralised as well.
/// </summary>
public static partial class CssSanitizer
{
    public static string Sanitize(string? css)
    {
        if (string.IsNullOrEmpty(css)) return string.Empty;

        // '<' is not a valid CSS token -> removing it kills </style> and <script> breakouts.
        string s = css.Replace("<", string.Empty);

        s = ImportRegex().Replace(s, "/* import entfernt */");
        s = ExpressionRegex().Replace(s, "/* expr */(");
        s = JavascriptRegex().Replace(s, "removed:");

        return s;
    }

    [GeneratedRegex("@import", RegexOptions.IgnoreCase)]
    private static partial Regex ImportRegex();

    [GeneratedRegex(@"expression\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex ExpressionRegex();

    [GeneratedRegex("javascript:", RegexOptions.IgnoreCase)]
    private static partial Regex JavascriptRegex();
}
