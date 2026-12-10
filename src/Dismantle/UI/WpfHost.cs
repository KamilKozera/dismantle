using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Dismantle.Localization;

namespace Dismantle.UI;

/// <summary>
/// WPF w aplikacji WinForms: jeden obiekt Application z motywem Fluent (Windows 11) i wspólnymi stylami.
/// Tworzony dopiero przy pierwszym otwarciu okna - program czekający w zasobniku nie płaci za WPF.
/// </summary>
internal static class WpfHost
{
    public static void Ensure()
    {
        if (Application.Current is not null) return;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // Wyjątki z okien WPF: tryb ścisły - awaria z raportem; normalnie - raport, wpis w dzienniku i program działa dalej.
        app.DispatcherUnhandledException += (_, e) =>
        {
            Program.OnUiException(e.Exception, "UI thread (WPF dispatcher)");
            e.Handled = true;
        };
#pragma warning disable WPF0001 // ThemeMode jest jeszcze oznaczone jako eksperymentalne
        app.ThemeMode = ThemeMode.System;
#pragma warning restore WPF0001
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/Dismantle;component/UI/Styles.xaml", UriKind.Relative),
        });
        Brand.Apply(app);
        // Zmiana motywu Windows (jasny/ciemny): kolory marki dla nowego motywu.
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is Microsoft.Win32.UserPreferenceCategory.General or Microsoft.Win32.UserPreferenceCategory.Color)
                app.Dispatcher.BeginInvoke(() => Brand.Apply(app));
        };
    }

    /// <summary>Styl ze wspólnego słownika (Styles.xaml).</summary>
    public static Style Style(string key) => (Style)Application.Current.FindResource(key);

    /// <summary>Zasób motywu (np. pędzel "TextFillColorSecondaryBrush").</summary>
    public static object Resource(string key) => Application.Current.FindResource(key);

    /// <summary>Powiąż tekst z tłumaczeniem - zmieni się sam po zmianie języka.</summary>
    public static T Localized<T>(this T element, DependencyProperty property, string key) where T : FrameworkElement
    {
        element.SetBinding(property, new Binding($"[{key}]") { Source = Loc.Instance, Mode = BindingMode.OneWay });
        return element;
    }

    /// <summary>TextBlock z przetłumaczonym tekstem.</summary>
    public static TextBlock Text(string key, string? style = null)
    {
        var tb = new TextBlock();
        if (style is not null) tb.Style = Style(style);
        return tb.Localized(TextBlock.TextProperty, key);
    }
}
