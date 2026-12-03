using System.IO;
using System.Text.RegularExpressions;

namespace MpvNet.Help;

public static class TitleHelp
{
    const int MaxMediaTitleLength = 100;
    const string DefaultMediaTitle = "Untitled Track";
    const string SpaceChars = ".,-_'\"‘’“”";
    const string RemovedChars = "@\\\u00b4`^\u00a8~#$*()+=[{}]|/;:><\u00b0\u00ba\u00aa" +
        "\u00ac\u00a2\u00a3\u00b3\u00b2\u00b9\u00a7\u00bd\u00bc\u00be\u00b1\u00a9" +
        "\u00b5\u2021\u0161\u2030\u2729";

    static readonly Regex SpacesRegex = new(@"\s+", RegexOptions.Compiled);
    static readonly Regex MpvNetSuffixRegex = new(@"\s+[-|]\s+mpv(?:\.net)?\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static string RetirarCaracteresExtendidos(string texto)
    {
        if (string.IsNullOrWhiteSpace(texto))
            return string.Empty;

        foreach (char c in SpaceChars)
            texto = texto.Replace(c, ' ');

        foreach (char c in RemovedChars)
            texto = texto.Replace(c.ToString(), " ");

        return NormalizeSpaces(texto);
    }

    public static string PrimeiraLetraDaPalavraMaiuscula(string texto)
    {
        if (string.IsNullOrWhiteSpace(texto))
            return string.Empty;

        string normalizedText = NormalizeSpaces(texto);
        string[] words = normalizedText.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        return string.Join(" ", words.Select(FormatWord));
    }

    public static string NormalizeMediaTitle(string texto)
    {
        string title = PrimeiraLetraDaPalavraMaiuscula(
            RetirarCaracteresExtendidos(
                RemoveSupportedExtension(
                    RemoveMpvNetSuffix(texto))));

        title = TruncateTitle(title);
        return string.IsNullOrWhiteSpace(title) ? GetDefaultMediaTitle() : title;
    }

    public static string TrimWindowTitleTemplate(string template)
    {
        if (template.EndsWith("} - mpv"))
            return template[..^6];

        return template.EndsWith("} - mpv.net") ? template[..^10] : template;
    }

    public static string FormatWindowTitle(string? title) =>
        title is null ? AppInfo.Product : NormalizeMediaTitle(title);

    public static string? GetAutomaticMediaTitleOverride(string path, string title)
    {
        // A network stream can publish a different title without reloading.
        if (FileTypes.IsStreamingUrl(path))
            return null;

        string normalized = NormalizeMediaTitle(title);
        return normalized.Length > 0 && normalized != title ? normalized : null;
    }

    public static string RemoveMpvNetSuffix(string texto)
    {
        if (string.IsNullOrWhiteSpace(texto))
            return string.Empty;

        return MpvNetSuffixRegex.Replace(texto, string.Empty);
    }

    static string RemoveSupportedExtension(string texto)
    {
        if (string.IsNullOrWhiteSpace(texto))
            return string.Empty;

        string value = texto.Trim();
        string ext = Path.GetExtension(value);

        if (string.IsNullOrEmpty(ext))
            return value;

        string normalizedExt = ext.TrimStart('.').ToLowerInvariant();

        if (!IsSupportedTitleExtension(normalizedExt))
            return value;

        return value[..^ext.Length];
    }

    static bool IsSupportedTitleExtension(string normalizedExt) =>
        FileTypes.IsVideo(normalizedExt) ||
        FileTypes.IsAudio(normalizedExt) ||
        FileTypes.IsPlaylist(normalizedExt) ||
        FileTypes.Subtitle.Contains(normalizedExt);

    static string NormalizeSpaces(string texto)
    {
        if (string.IsNullOrWhiteSpace(texto))
            return string.Empty;

        return SpacesRegex.Replace(texto.Trim(), " ");
    }

    static string TruncateTitle(string title)
    {
        title = NormalizeSpaces(title);

        if (title.Length <= MaxMediaTitleLength)
            return title;

        return title[..MaxMediaTitleLength].Trim();
    }

    static string GetDefaultMediaTitle() => TranslationProvider.Current?.Gettext(DefaultMediaTitle) ?? DefaultMediaTitle;

    static string FormatWord(string word)
    {
        if (string.IsNullOrWhiteSpace(word))
            return string.Empty;

        string normalizedWord = word.Trim();
        return string.Concat(char.ToUpper(normalizedWord[0]), normalizedWord[1..].ToLower());
    }
}
