using System.Globalization;

// Unrelated extraction harnesses retain their original source-language assertions.
// LocalizationRegression compiles the real UiText/catalog/helper with platform-only stubs.
internal static class UiText
{
    public static string T(string source) { return source; }
    public static string Get(string chinese, string english, string traditional) { return chinese; }
    public static string Format(string source, params object[] values)
    {
        return string.Format(CultureInfo.InvariantCulture, source, values);
    }
}
