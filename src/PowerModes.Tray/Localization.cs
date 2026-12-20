using System.Globalization;

namespace PowerModes.Tray;

internal static class Locale
{
    public static bool English => S.Culture?.TwoLetterISOLanguageName == "en";
    public static void Apply(string code) => S.Culture = CultureInfo.GetCultureInfo(code == "en" ? "en-US" : "ru-RU");
    public static string Format(string format, params object[] values) => string.Format(S.Culture, format, values);

    // Language is a local UI preference. Keep it independent of the Windows service and its profile settings.
    public static string FilePath(bool preview)
    {
        var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerModes");
        return Path.Combine(preview ? Path.Combine(home, "Preview") : home, "language.txt");
    }

    public static string Read(string path)
    {
        try { return File.Exists(path) && File.ReadAllText(path).Trim() == "en" ? "en" : "ru"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "ru"; }
    }

    public static bool Save(string path, string code)
    {
        if (code is not ("ru" or "en")) return false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", code);
            File.Move(path + ".tmp", path, true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    // v1 sends Russian messages, even to English clients. Use the neutral resource values
    // as wire tokens so an already running service needs no upgrade or configuration change.
    internal static string Neutral(string key) => S.ResourceManager.GetString(key, CultureInfo.InvariantCulture)!;
    private static readonly Dictionary<string, string> WireKeys = new[]
    {
        nameof(S.ManualReason), nameof(S.TemporaryReason), nameof(S.BatteryReason), nameof(S.RuleReason),
        nameof(S.NoBatteryChoice), nameof(S.CorruptSettings), nameof(S.InvalidSettings), nameof(S.MissingMode),
        nameof(S.InvalidPath), nameof(S.InvalidBattery), nameof(S.UnknownMode), nameof(S.UnknownCommand),
        nameof(S.ProfilesTooLarge), nameof(S.BadRequest), nameof(S.OutOfRange), nameof(S.PreviewFile), nameof(S.UxtuMissing),
        nameof(S.UxtuFailed), nameof(S.UxtuTimeout), nameof(S.HybridFailed), nameof(S.IdleGpuFailed), nameof(S.RestoreGpuFailed),
        nameof(S.GpuWaiting), nameof(S.GpuEjectRejected),
        nameof(S.FanUnsupported), nameof(S.FanFailed), nameof(S.FanAdapter), nameof(S.FanRestoreFailed), nameof(S.FanYielded)
    }.ToDictionary(Neutral, StringComparer.Ordinal);

    public static string ServiceText(string text)
    {
        if (!English || string.IsNullOrEmpty(text)) return text;
        if (WireKeys.TryGetValue(text, out var key)) return S.ResourceManager.GetString(key, S.Culture)!;
        var prefix = Neutral(nameof(S.RulePrefix)).Split("{0}")[0];
        if (text.StartsWith(prefix, StringComparison.Ordinal)) return Format(S.RulePrefix, text[prefix.Length..]);
        if (text.StartsWith(Neutral(nameof(S.DataAccess)), StringComparison.Ordinal)) return S.DataAccess;
        if (text.StartsWith(Neutral(nameof(S.Unconfirmed)), StringComparison.Ordinal))
        {
            string detail = text[Neutral(nameof(S.Unconfirmed)).Length..].Trim();
            var codePrefix = Neutral(nameof(S.UxtuCode)).Split("{0}")[0];
            if (detail.StartsWith(codePrefix, StringComparison.Ordinal))
                return S.Unconfirmed + " " + Format(S.UxtuCode, detail[codePrefix.Length..].TrimEnd('.'));
            if (WireKeys.TryGetValue(detail, out key)) return S.Unconfirmed + " " + S.ResourceManager.GetString(key, S.Culture);
            return S.Unconfirmed;
        }
        return S.RequestFailed;
    }
}
