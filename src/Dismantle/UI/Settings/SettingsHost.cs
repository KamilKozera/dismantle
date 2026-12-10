using Dismantle.Config;
using Dismantle.Core;

namespace Dismantle.UI.Settings;

/// <summary>To, czego okna WPF (ustawienia, samouczek) potrzebują od reszty programu.</summary>
/// <param name="Store">Konfiguracja i jej zapis.</param>
/// <param name="Controller">Stan nakładki (zmiany widać od razu na ekranie).</param>
/// <param name="GeneralChanged">Zmieniono ustawienia ogólne (klawisz, język…) - zastosuj je.</param>
/// <param name="ConfigReplaced">Cała konfiguracja podmieniona (np. „Cofnij zmiany”).</param>
/// <param name="OpenTour">Otwórz samouczek.</param>
internal sealed record SettingsHost(
    ConfigStore Store,
    FocusController Controller,
    Action GeneralChanged,
    Action<AppConfig> ConfigReplaced,
    Action OpenTour);
