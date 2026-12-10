<p align="center"><img src="docs/images/logo.png" width="88" alt=""></p>
<h1 align="center">Dismantle</h1>

<p align="center">
  <img src="docs/images/demo.gif" width="760" alt="Dismantle w działaniu: strona jest przyciemniona, a jasne zostaje tylko zdanie pod myszką, zdanie po zdaniu">
</p>

<p align="center">
  <b>Przyciemnia na ekranie wszystko poza tym, co czytasz.</b><br>
  Jedna linia, jedno zdanie, jeden akapit naraz - w każdym programie.
</p>

<p align="center">
  <a href="../../releases/latest"><b>Pobierz dla Windows</b></a> ·
  <a href="README.md">English</a> ·
  <a href="CHANGELOG.md">Co nowego</a>
</p>

---

Ściany tekstu rozpraszają uwagę we wszystkie strony. Dismantle kładzie na ekran miękką, ciemną warstwę i zostawia
jasne okienko tylko wokół tego, na czym się skupiasz: zdania pod myszką, linijki do czytania, prostokąta za kursorem,
jednej tabeli albo obrazka, albo okna, w którym pracujesz.

Powstał z myślą o osobach z ADHD, ale pomaga każdemu, kto się uczy, czyta długie dokumenty albo gubi się na zatłoczonych stronach.

- **Działa wszędzie** - przeglądarki, PDF-y, Word, OneNote, Notion, slajdy, komunikatory, skany.
- **Jeden klawisz** - naciśnij <kbd>prawy Ctrl</kbd>, żeby się skupić; przytrzymaj, żeby zerknąć na cały ekran.
- **Prywatnie** - tekst rozpoznaje sam Windows na Twoim komputerze. Bez kont, bez śledzenia, bez internetu.
- **Lekko** - nakładkę rysuje karta graficzna, nie blokuje myszy, a wyłączona nie zużywa procesora.
- **7 języków** - English, Polski, Deutsch, Français, Español, Italiano, Русский.

## Tryby

| Tryb | Co zostaje jasne |
|---|---|
| **Tekst pod myszką** | **Linia**, **zdanie** albo **akapit** pod kursorem. Dismantle czyta ekran wbudowanym w Windows rozpoznawaniem tekstu (OCR), więc działa w każdym programie. <kbd>Prawy Ctrl</kbd> + <kbd>↓</kbd> / <kbd>↑</kbd> przechodzi do następnego lub poprzedniego fragmentu bez ruszania myszą. |
| **Element pod myszką** | Akapit, obrazek, tabela, komórka, punkt listy albo przycisk - z dokładnymi granicami z UI Automation (z tego samego korzystają czytniki ekranu). Kółko z wciśniętym <kbd>prawym Ctrl</kbd> wybiera większy lub mniejszy element (komórka → wiersz → tabela). |
| **Prostokąt** | Zaokrąglony prostokąt za myszką. Przeciągnij z wciśniętym <kbd>prawym Ctrl</kbd>, żeby zmienić rozmiar. |
| **Linijka** | Poziomy pas na szerokość okna - do czytania linijka po linijce. |
| **Aktywne okno** | Tylko okno, w którym pracujesz. |

<p align="center">
  <img src="docs/images/demo-paragraph.png" width="49%" alt="Tryb akapitu">
  <img src="docs/images/demo-line.png" width="49%" alt="Tryb linii">
</p>

Każdy tryb można zapisać jako **profil** z własnym wyglądem: kolor i siła przyciemnienia, zaokrąglone rogi, miękka
krawędź, obwódka albo poświata. Pierwsze dziewięć profili ma skróty: <kbd>prawy Ctrl</kbd> + <kbd>1</kbd>…<kbd>9</kbd>.

## Zrzuty ekranu

<table>
  <tr>
    <td><img src="docs/images/settings-home.png" alt="Ustawienia: strona Start"></td>
    <td><img src="docs/images/settings-profiles-dark.png" alt="Ustawienia: profile z podglądem na żywo, ciemny motyw"></td>
  </tr>
  <tr>
    <td align="center">Ustawienia w stylu Windows 11, jasne albo ciemne</td>
    <td align="center">Profile z podglądem, który wypróbujesz myszką</td>
  </tr>
  <tr>
    <td><img src="docs/images/tour-key.png" alt="Samouczek: wypróbuj klawisz Dismantle"></td>
    <td align="center"><img src="docs/images/tray-menu.png" alt="Menu w zasobniku"><br><br><img src="docs/images/osd.png" alt="Podpowiedź na ekranie"></td>
  </tr>
  <tr>
    <td align="center">Dwuminutowy samouczek przy pierwszym uruchomieniu</td>
    <td align="center">Menu w zasobniku i podpowiedzi na ekranie</td>
  </tr>
</table>

<sub>Zrzuty pokazują wersję angielską; program sam wybiera język systemu, a zmienisz go w ustawieniach albo w samouczku.</sub>

## Instalacja

Pobierz najnowszą wersję ze strony [**Releases**](../../releases/latest):

- **`Dismantle-<wersja>-setup.exe`** - instalator (polecany). Instaluje dla bieżącego użytkownika bez uprawnień
  administratora, dodaje skrót do menu Start i - jeśli chcesz - skrót na pulpicie i autostart.
  Odinstalujesz go w *Ustawienia Windows → Aplikacje*.
- **`Dismantle-<wersja>-win-x64-portable.zip`** - wersja przenośna: rozpakuj gdziekolwiek i uruchom `Dismantle.exe`.

Obie wersje mają wszystko w środku - nie trzeba instalować .NET.

**Wymagania:** Windows 10 (wersja 2004 lub nowsza) albo Windows 11, 64-bit. Tryb tekstu potrzebuje języka Windows
z rozpoznawaniem tekstu. Zwykle jest instalowany razem z językiem systemu; inny dodasz w
*Ustawienia → Czas i język → Język i region*.

> Dismantle nie jest jeszcze podpisany płatnym certyfikatem, więc filtr SmartScreen może napisać, że
> „System Windows ochronił ten komputer”. Kliknij **Więcej informacji → Uruchom mimo to**.
> Zawsze możesz też zbudować program samodzielnie z tego repozytorium.

## Pierwsze kroki

1. Uruchom Dismantle. Za pierwszym razem otworzy się krótki samouczek, a potem ikona poczeka w zasobniku obok zegara.
2. **Naciśnij** <kbd>prawy Ctrl</kbd> - wszystko poza obszarem pod myszką przygaśnie. Naciśnij jeszcze raz, żeby wyłączyć.
3. **Przytrzymaj** <kbd>prawy Ctrl</kbd>, żeby zerknąć na cały ekran; puść, żeby wrócić.
4. <kbd>Prawy Ctrl</kbd> + <kbd>M</kbd> zmienia tryb, <kbd>prawy Ctrl</kbd> + <kbd>1</kbd>…<kbd>9</kbd> - profil.
5. Prawy klik na ikonie w zasobniku: profile, tryby i **Ustawienia**. Ponowne uruchomienie `Dismantle.exe` też otwiera ustawienia.

## Klawiatura i mysz

Wszystko robi się jednym **klawiszem Dismantle** - domyślnie <kbd>prawym Ctrl</kbd>. Nie koliduje ze skrótami
na <kbd>Alt</kbd> menedżerów okien ani z polskimi literami na <kbd>AltGr</kbd>. Inny klawisz wybierzesz w ustawieniach.

| Skrót | Działanie |
|---|---|
| <kbd>Prawy Ctrl</kbd> (krótko) | Włącz / wyłącz przyciemnianie |
| <kbd>Prawy Ctrl</kbd> (przytrzymaj) | Zerknij na cały ekran; gdy przyciemnianie jest wyłączone - przyciemnij na chwilę |
| <kbd>Prawy Ctrl</kbd> + <kbd>1</kbd>…<kbd>9</kbd> | Zmień profil |
| <kbd>Prawy Ctrl</kbd> + <kbd>M</kbd> | Następny tryb |
| <kbd>Prawy Ctrl</kbd> + <kbd>↓</kbd> / <kbd>↑</kbd> | Następna / poprzednia linia, zdanie, akapit albo element |
| <kbd>Prawy Ctrl</kbd> + <kbd>B</kbd> | Blokada w pionie: jasne pole rusza się tylko w górę i w dół |
| <kbd>Prawy Ctrl</kbd> + <kbd>P</kbd> | Przypnij jasne pole w miejscu / odepnij |
| <kbd>Prawy Ctrl</kbd> + kółko myszy | Wysokość. Tryb tekstu: linia → zdanie → akapit. Tryb elementu: większy lub mniejszy element |
| <kbd>Prawy Ctrl</kbd> + <kbd>Shift</kbd> + kółko | Szerokość; w linijce, trybie tekstu i elementu - siła przyciemnienia |
| <kbd>Prawy Ctrl</kbd> + przeciągnij | Rozciągnij jasne pole |
| Lewy klik na ikonie w zasobniku | Włącz / wyłącz przyciemnianie |

<kbd>M</kbd>, <kbd>B</kbd>, <kbd>P</kbd>, strzałki, kółko i przeciąganie reagują tylko przy włączonym przyciemnianiu.
W pozostałym czasie <kbd>Ctrl</kbd> z tymi klawiszami działa w programach normalnie - podobnie jak wszystkie inne skróty z <kbd>Ctrl</kbd>.

## Jak działa rozpoznawanie tekstu

- Dismantle używa silnika OCR wbudowanego w Windows. **Wszystko zostaje na Twoim komputerze.**
- Robi zrzut pasa ekranu wokół myszy, rozpoznaje linie i składa je w akapity i zdania. Ruch myszy w tym pasie
  nie wymaga nowego OCR; przewinięcie albo zmiana tekstu uruchamia go ponownie, a drobne animacje (kręciołek,
  zegar, migający kursor) - nie, żeby oszczędzać procesor.
- Końce zdań uwzględniają skróty we wszystkich siedmiu językach (*np.*, *m.in.*, *e.g.*, *z. B.*, *p. ex.*, *т. е.*),
  inicjały, liczby, wielokropki, cudzysłowy i punkty list. Akapity rozdzielają odstępy, wcięcia pierwszego wiersza i nagłówki.
- Bardzo mały tekst (ok. 11 px) jest automatycznie rozpoznawany jeszcze raz w powiększeniu 2×, co znacznie poprawia dokładność.
- Warstwa przyciemnienia jest ukryta przed przechwytywaniem ekranu, żeby OCR widział prawdziwy tekst. Efekt uboczny:
  na zrzutach ekranu i podczas udostępniania ekranu przyciemnienia nie widać.

## Ustawienia

Otworzysz je z menu w zasobniku. Każdą zmianę widać od razu - w podglądzie i na ekranie (gdy przyciemnianie jest
włączone) - i zapisuje się sama. **Cofnij zmiany** przywraca wszystko do stanu z chwili otwarcia okna.

Wszystkie ustawienia są w pliku `%APPDATA%\Dismantle\config.json`. Możesz go edytować ręcznie - Dismantle wczyta go
od razu po zapisaniu, a jeśli w pliku jest błąd, zostanie przy poprzednich ustawieniach.

<details>
<summary><b>Pola profilu w config.json</b></summary>

Wymiary są w pikselach logicznych (przy skalowaniu 125% wartość 100 to 125 pikseli na ekranie).

| Pole | Znaczenie | Przykład |
|---|---|---|
| `name` | Nazwa profilu | `"Linijka"` |
| `mode` | `Spotlight` (prostokąt), `Ruler` (linijka), `Text`, `Element` albo `ActiveWindow` | `"Text"` |
| `textUnit` | Tryb tekstu: `Line`, `Sentence` albo `Paragraph` | `"Sentence"` |
| `textPadding` | Margines wokół podświetlonego tekstu lub elementu | `6` |
| `width`, `height` | Rozmiar jasnego pola | `760`, `200` |
| `offsetX`, `offsetY` | Przesunięcie względem kursora | `0`, `-40` |
| `cornerRadius` | Zaokrąglenie rogów | `18` |
| `feather` | Szerokość miękkiej krawędzi (0 = ostra) | `28` |
| `dimColor`, `dimOpacity` | Kolor i siła przyciemnienia (0-1) | `"#000000"`, `0.72` |
| `borderColor`, `borderWidth`, `borderOpacity` | Obwódka | `"#5AB4FF"`, `2`, `0.9` |
| `glow` | Poświata wokół jasnego pola (0 = brak) | `14` |
| `smoothing` | Płynność ruchu w sekundach (0 = natychmiast) | `0.07` |
| `deadZone` | O ile musi ruszyć się mysz, zanim ruszy jasne pole | `3` |
| `axisLock` | `None`, `Vertical` albo `Horizontal` | `"None"` |
| `monitors` | `All` albo `CursorMonitor` | `"All"` |
| `rulerSpan` | `ActiveWindow`, `WindowUnderCursor` albo `Monitor` | `"ActiveWindow"` |

Pola ogólne: `activeProfile`, `language` (`auto`, `en`, `pl`, `de`, `fr`, `es`, `it`, `ru`), `ocrLanguage`
(`auto` albo tag języka Windows, np. `pl`), `dismantleKey` (`RightCtrl`, `RightShift`, `Apps`, `ScrollLock`, `Pause`,
`Insert`, `F13`…`F24`), `holdDelayMs`, `fadeMs`, `startEnabled`, `showOsd`.
</details>

<details>
<summary><b>Wiersz poleceń</b></summary>

Każda funkcja Dismantle jest też komendą: przydaje się w skryptach, programach do skrótów i dla agentów AI. Służy do
tego `Dismantle.com`, wersja konsolowa obok `Dismantle.exe` (instalator może dodać ją do PATH jako `dismantle`):

```powershell
dismantle status                  # czy działa, jaki tryb i profil
dismantle on                      # włącz przyciemnianie (off, toggle, peek)
dismantle mode text               # spotlight, ruler, text, element, activeWindow, next
dismantle profile select 2        # jak prawy Ctrl + 2
dismantle profile set opacity 80%
dismantle config validate         # każdy problem w config.json z linią, kolumną i poprawką
dismantle doctor                  # sprawdź języki OCR, GPU, hak klawiatury, ustawienia
dismantle logs tail --level warn  # ostatnie wpisy dziennika z miejscem w kodzie
dismantle help                    # wszystkie komendy; `dismantle commands --json` dla narzędzi
```

`--json` daje wynik do odczytu maszynowego. Kody wyjścia, kody błędów (`dismantle errors`), dziennik i tryb
deweloperski opisuje [AGENTS.md](AGENTS.md) (po angielsku). Opcje startu: `--on` (od razu przyciemnia), `--tour`
(samouczek). `--config-dir FOLDER` (albo `DISMANTLE_CONFIG_DIR`) używa osobnego folderu ustawień i osobnej kopii
programu, np. do testów.
</details>

<details>
<summary><b>Wskazówka dla menedżerów okien (GlazeWM)</b></summary>

Żeby okno ustawień pływało nad innymi oknami, dopisz w `~/.glzr/glazewm/config.yaml` w sekcji `window_rules`:

```yaml
  - commands: ['set-floating']
    match:
      - window_process: { equals: 'Dismantle' }
```

Okno ustawień dopasowuje się też do wąskich kafelków: pasek boczny zmienia się w same ikony, a lista profili przechodzi nad edycję.
</details>

## Budowanie ze źródeł

Potrzebujesz [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet publish src/Dismantle -c Release -o dist
dist\Dismantle.exe
```

Wersja przenośna (zip) i instalator (instalator wymaga [Inno Setup 6](https://jrsoftware.org/isinfo.php),
`winget install JRSoftware.InnoSetup`):

```powershell
powershell -ExecutionPolicy Bypass -File build/package.ps1
```

Pliki pojawią się w `artifacts/`. Wypchnięcie taga, np. `v1.0.0`, uruchamia
[workflow wydania](.github/workflows/release.yml), który buduje obie paczki i publikuje wydanie na GitHubie.

## Tłumaczenia

Każdy język to jeden plik JSON w [`src/Dismantle/Localization`](src/Dismantle/Localization).
Poprawki i nowe języki są bardzo mile widziane - zobacz [CONTRIBUTING.md](CONTRIBUTING.md).

## Prywatność

Dismantle nie łączy się z internetem. Czyta ekran tylko wtedy, gdy działa tryb tekstu, wynik trzyma w pamięci i nigdzie
go nie zapisuje ani nie wysyła. Ustawienia, dziennik i raporty awarii są w `%APPDATA%\Dismantle`.

## Licencja

Dismantle jest darmowy do użytku osobistego oraz dla organizacji niekomercyjnych, takich jak szkoły, fundacje
i instytucje publiczne, na zasadach [PolyForm Noncommercial License 1.0.0](LICENSE).

**Użycie komercyjne** (np. w firmie albo przez pracownika do pracy) wymaga płatnej licencji. Aby ją kupić, załóż
zgłoszenie (issue) zatytułowane "Commercial license" albo napisz do autora przez [GitHub](https://github.com/KamilKozera).

Dismantle korzysta z [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows) do obsługi Direct3D
i DirectComposition oraz z wbudowanych w Windows interfejsów OCR i UI Automation. Ich licencje są w pliku
[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
