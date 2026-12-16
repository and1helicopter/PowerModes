using System.Collections;
using System.Globalization;
using System.Text;
using PowerModes.Core;
using PowerModes.Tray;

namespace PowerModes.Tests;

public sealed class LocalizationTests : IDisposable
{
    public void Dispose() => Locale.Apply("ru");

    [Fact]
    public void EnglishSatelliteHasEveryLabelAndFormatArgument()
    {
        static Dictionary<string, string> Entries(CultureInfo culture) =>
            Strings.ResourceManager.GetResourceSet(culture, true, false)!.Cast<DictionaryEntry>()
                .ToDictionary(entry => (string)entry.Key, entry => (string)entry.Value!);

        var russian = Entries(CultureInfo.InvariantCulture);
        var english = Entries(CultureInfo.GetCultureInfo("en"));
        Assert.NotEmpty(russian);
        Assert.Equal(russian.Keys.Order(), english.Keys.Order());
        foreach (var (key, label) in english)
        {
            Assert.False(string.IsNullOrWhiteSpace(label), key);
            Assert.DoesNotMatch("[А-Яа-яЁё]", label);
            Assert.Equal(CompositeFormat.Parse(russian[key]).MinimumArgumentCount, CompositeFormat.Parse(label).MinimumArgumentCount);
        }
    }

    [Fact]
    public void SwitchReusesModeViewsAndPhysicalShortcut()
    {
        var mode = ModeView.For(PowerMode.Game);
        var settings = ModeSettings.Defaults[mode.Id];
        var hotkey = new Hotkey();
        Locale.Apply("en");
        Assert.Equal("Gaming", mode.Name);
        Assert.Equal("3.8 GHz", Ui.Frequency(3800));
        Assert.Contains("45–55 W", ModeView.Limits(settings));
        Assert.Equal("Ctrl + Alt + \u0060", Ui.KeyName(hotkey));
        Locale.Apply("ru");
        Assert.Equal("Игровой", mode.Name);
        Assert.Equal("3,8 ГГц", Ui.Frequency(3800));
        Assert.Contains("45–55 Вт", ModeView.Limits(settings));
        Assert.Equal("Ctrl + Alt + Ё", Ui.KeyName(hotkey));
    }

    [Theory]
    [InlineData("Выбран вручную", "Selected manually")]
    [InlineData("Ограничение от батареи", "Limited on battery")]
    [InlineData("из-за Моя игра.exe", "Set by Моя игра.exe")]
    [InlineData("Лимиты не подтверждены. UXTU не отвечает.", "Limits could not be confirmed. UXTU is not responding.")]
    [InlineData("Лимиты не подтверждены. UXTU вернул код 7.", "Limits could not be confirmed. UXTU returned code 7.")]
    public void ServiceMessagesKeepNamesAndCodes(string message, string expected)
    {
        Locale.Apply("ru");
        Assert.Equal(message, Locale.ServiceText(message));
        Locale.Apply("en");
        Assert.Equal(expected, Locale.ServiceText(message));
    }

    [Fact]
    public void LanguageUsesASeparatePreferenceAndFallsBackToRussian()
    {
        Assert.NotEqual(Locale.FilePath(true), Locale.FilePath(false));
        var dir = Directory.CreateTempSubdirectory("PowerModes-language-");
        var path = Path.Combine(dir.FullName, "language.txt");
        try
        {
            Assert.Equal("ru", Locale.Read(path));
            Assert.True(Locale.Save(path, "en"));
            Assert.False(Locale.Save(path, "invalid"));
            Assert.Equal("en", Locale.Read(path));
            Assert.True(Locale.Save(path, "ru"));
            Assert.Equal("ru", Locale.Read(path));
            File.WriteAllText(path, "invalid");
            Assert.Equal("ru", Locale.Read(path));
        }
        finally
        {
            File.Delete(path);
            dir.Delete();
        }
    }
}
