using System.Globalization;
using System.Xml;
using Microsoft.UI.Xaml;

namespace PredatorLite.App.Services;

public sealed class LocalizationService
{
    private const string XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

    private Dictionary<string, string> _strings = new();
    private int _resourcePosition = -1;

    public event EventHandler? LanguageChanged;

    public string CurrentLanguage { get; private set; } = "zh-CN";

    public void SetLanguage(string language)
    {
        string normalized = string.Equals(language, "en-US", StringComparison.OrdinalIgnoreCase)
            ? "en-US"
            : "zh-CN";
        if (_strings.Count > 0 && string.Equals(normalized, CurrentLanguage, StringComparison.Ordinal))
        {
            return;
        }

        string resourceName = normalized == "en-US" ? "enUS" : "zhCN";
        Dictionary<string, string> strings = LoadStrings(resourceName);
        ResourceDictionary dictionary = new();
        foreach ((string key, string value) in strings)
        {
            dictionary.Add(key, value);
        }

        IList<ResourceDictionary> dictionaries = Application.Current.Resources.MergedDictionaries;
        if (_resourcePosition >= 0 && _resourcePosition < dictionaries.Count)
        {
            dictionaries.RemoveAt(_resourcePosition);
        }

        _resourcePosition = Math.Min(1, dictionaries.Count);
        dictionaries.Insert(_resourcePosition, dictionary);
        _strings = strings;
        CurrentLanguage = normalized;
        CultureInfo culture = CultureInfo.GetCultureInfo(normalized);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    public string Get(string key) =>
        _strings.TryGetValue(key, out string? value) ? value : key;

    private static Dictionary<string, string> LoadStrings(string resourceName)
    {
        string resourcePath = $"PredatorLite.Localization.Strings.{resourceName}.xml";
        using Stream stream = typeof(LocalizationService).Assembly
            .GetManifestResourceStream(resourcePath) ??
            throw new InvalidOperationException($"Localization resource not found: {resourcePath}");
        XmlReaderSettings settings = new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = true
        };
        using XmlReader reader = XmlReader.Create(stream, settings);
        Dictionary<string, string> strings = new(256, StringComparer.Ordinal);
        if (!reader.Read())
        {
            return strings;
        }

        while (!reader.EOF)
        {
            if (reader.NodeType == XmlNodeType.Element &&
                string.Equals(reader.LocalName, "String", StringComparison.Ordinal))
            {
                string? key = reader.GetAttribute("Key", XamlNamespace);
                if (!string.IsNullOrWhiteSpace(key))
                {
                    string value = reader.ReadElementContentAsString();
                    strings.Add(key, value);
                    continue;
                }
            }

            if (!reader.Read())
            {
                break;
            }
        }

        return strings;
    }
}
