
using NGettext.Wpf;

using System.Globalization;

namespace MpvNet.Windows.WPF;

public class WpfTranslator : ITranslator
{
    // Publish the language and its resolved culture together to UI and player threads.
    sealed record LocalizedCulture(string Language, CultureInfo Culture);
    volatile LocalizedCulture? _localizerCulture;

    public static event EventHandler<CultureInfo>? LanguageChanged;

    public string Gettext(string msgId)
    {
        InitNGettextWpf();
        // ITranslator has an explicit context API. A literal '|' in an mpv
        // option such as <N|inf|no> must not be parsed as context syntax.
        return Translation.Localizer!.Catalog.GetString(msgId);
    }

    public string GetParticularString(string context, string text)
    {
        InitNGettextWpf();
        return Translation.GetParticularString(context, text);
    }

    void InitNGettextWpf()
    {
        string language = App.Language;
        var current = _localizerCulture;
        if (current != null && current.Language == language && Translation.Localizer != null)
        {
            ApplyThreadCulture(current.Culture);
            return;
        }

        CultureInfo culture = LocalizationService.GetCulture(language);
        ApplyThreadCulture(culture);

        if (Translation.Localizer == null)
        {
            CompositionRoot.Compose("mpvnet", culture, AppPaths.Locale);
            _localizerCulture = new(language, culture);
            return;
        }

        Translation.Localizer.CultureTracker.CurrentCulture = culture;
        _localizerCulture = new(language, culture);
        LanguageChanged?.Invoke(this, culture);
    }

    static void ApplyThreadCulture(CultureInfo culture)
    {
        // Gettext selects text; regional numbers/calendar remain the user's.
        CultureInfo.CurrentUICulture = culture;
        InterfaceLayout.ApplyCulture(culture);
    }

    public static string GetEffectiveLanguage(string name)
    {
        return LocalizationService.ResolveMpvNetLanguage(name);
    }

    public static string GetEffectiveLanguageFromAlang(string? alang)
    {
        return LocalizationService.ResolveFromMpvLanguageList(alang);
    }
}
