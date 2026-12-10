# Dismantle

Przyciemnia ekran poza wybranym fragmentem, żeby łatwiej było się skupić na tym,
co właśnie czytasz. Działa na Windowsie 10/11, nad wszystkimi programami
(przeglądarka, PDF, Word, Claude…), na wielu monitorach.

Nakładka jest rysowana przez kartę graficzną (Direct3D 11 + DirectComposition),
nie blokuje myszy ani klawiatury i gdy jest wyłączona — nie zużywa procesora.

## Instalacja

Pobierz najnowszą wersję ze strony **Releases** tego repozytorium. Do wyboru:

- **`Dismantle-<wersja>-setup.exe`** — instalator (polecany). Instaluje bez uprawnień
  administratora do `%LOCALAPPDATA%\Programs\Dismantle`, dodaje skrót do menu Start,
  opcjonalnie skrót na pulpicie i autostart. Odinstalowanie: *Ustawienia Windows → Aplikacje*.
  Ustawienia (`%APPDATA%\Dismantle`) zostają po odinstalowaniu.
- **`Dismantle-<wersja>-win-x64-portable.zip`** — wersja przenośna: rozpakuj gdziekolwiek
  i uruchom `Dismantle.exe`.

W obu przypadkach to jeden plik `Dismantle.exe` z wbudowanym .NET — nic nie trzeba doinstalowywać.

Wymagania: Windows 10 (2004 lub nowszy) albo Windows 11, 64-bit. Tryb „tekst pod myszką”
potrzebuje pakietu OCR języka (polski jest instalowany razem z polskim językiem Windows;
inaczej: *Ustawienia → Czas i język → Język → Polski → Opcje → Rozpoznawanie tekstu*).

> Program nie jest podpisany certyfikatem, więc przy pierwszym uruchomieniu Windows może
> pokazać „System Windows ochronił ten komputer”. Kliknij *Więcej informacji → Uruchom mimo to*.

## Budowanie ze źródeł

Wymaga .NET 10 SDK.

```powershell
dotnet publish src/Dismantle -c Release -o dist
```

Potem uruchom `dist\Dismantle.exe`. Ikona pojawi się w zasobniku obok zegara.

### Paczki do rozesłania

```powershell
powershell -ExecutionPolicy Bypass -File build/package.ps1
```

W folderze `artifacts/` powstaje wersja przenośna (zip) i — jeśli jest zainstalowany
[Inno Setup 6](https://jrsoftware.org/isinfo.php) (`winget install JRSoftware.InnoSetup`) — instalator.
Skrypt instalatora: `build/installer.iss`. Ikona programu: `build/make-icon.ps1`.

### Wydanie na GitHubie

Workflow `.github/workflows/release.yml` buduje obie paczki na serwerach GitHuba
i publikuje je jako nowe wydanie, gdy wypchniesz tag z wersją:

```powershell
git tag v1.0.0
git push origin v1.0.0
```

Numer z taga trafia do programu i nazw plików. Workflow można też uruchomić ręcznie
(*Actions → Release → Run workflow*) — wtedy tylko buduje paczki i zostawia je jako artefakt.

## Uruchamianie

**Ustawienia:** prawy klik na ikonie → *Ustawienia…* albo po prostu uruchom
`Dismantle.exe` jeszcze raz (gdy już działa, otworzy się okno ustawień).
Tam jest też opcja **Uruchamiaj razem z Windowsem**.

Parametr `--on` uruchamia od razu z włączonym przyciemnianiem.

## Okno ustawień

- **Profile** — lista profili (dodaj, duplikuj, usuń, zmień kolejność); numer na liście to skrót
  Prawy Ctrl + numer. Zaznaczony profil jest aktywny.
- Suwaki: rozmiar, przesunięcie, przyciemnienie, kolor, zaokrąglenie rogów, miękka krawędź,
  obwódka, poświata, płynność ruchu, strefa martwa, blokada osi, monitory, szerokość linijki.
- **Podgląd na ekranie** — przyciemnienie jest włączone, a każda zmiana widoczna od razu;
  samo okno ustawień zawsze zostaje jasne.
- Wszystko zapisuje się samo. **Cofnij zmiany** przywraca stan z chwili otwarcia okna.
- Zakładka **Ogólne**: klawisz Dismantle, czas przytrzymania, autostart, podpowiedzi na ekranie.

> GlazeWM układa okno ustawień w kafelek. Jeśli wolisz, żeby pływało nad innymi oknami,
> dopisz w `~/.glzr/glazewm/config.yaml` w sekcji `window_rules`:
>
> ```yaml
>   - commands: ['set-floating']
>     match:
>       - window_process: { equals: 'Dismantle' }
> ```

## Sterowanie

Wszystko robi się jednym **klawiszem Dismantle** — domyślnie **prawy Ctrl**
(nie koliduje ze skrótami GlazeWM na Alt ani z polskimi literami na AltGr).

| Skrót | Działanie |
|---|---|
| Prawy Ctrl (krótko) | włącz / wyłącz przyciemnianie |
| Prawy Ctrl (przytrzymaj) | chwilowo odwróć: gdy włączone — zerknij na cały ekran; gdy wyłączone — przyciemnij na chwilę |
| Prawy Ctrl + 1…9 | wybierz profil (i włącz) |
| Prawy Ctrl + przeciągnij myszą (lewy przycisk) | rozciągnij fragment: w prawo — szerzej, w lewo — węziej, w dół — wyżej, w górę — niżej |
| Prawy Ctrl + kółko | wysokość; tekst: w górę — większy kawałek (linia → zdanie → akapit); element: w górę — większy element (komórka → wiersz → tabela); „aktywne okno” — siła przyciemnienia |
| Prawy Ctrl + Shift + kółko | szerokość (w linijce, trybie tekstu i elementu — siła przyciemnienia) |
| Prawy Ctrl + ↓ / ↑ | tekst: następna / poprzednia linia, zdanie albo akapit; element: sąsiedni element — bez ruszania myszą |
| Prawy Ctrl + M | następny tryb: prostokąt → linijka → tekst → element → aktywne okno |
| Prawy Ctrl + B | blokada osi — prostokąt rusza się tylko w pionie |
| Prawy Ctrl + P | przypnij jasny fragment w miejscu / odepnij |
| Lewy klik na ikonie | włącz / wyłącz |

M, B, P, kółko i przeciąganie działają tylko wtedy, gdy przyciemnienie jest włączone —
inaczej Ctrl+B/M/P i Ctrl+klik działają w programach normalnie. Strzałki działają tylko
w trybie tekstu (inaczej Ctrl+strzałki skaczą o słowo, jak zwykle). Inne kombinacje
z prawym Ctrl (np. Ctrl+C) zawsze działają normalnie. Zmiany rozmiaru zapisują się
w aktywnym profilu.

## Tryby

- **Prostokąt** — jasny prostokąt podąża za myszką.
- **Linijka** — poziomy pas na szerokość aktywnego okna (gdy kursor jest poza nim — okna pod kursorem).
- **Tekst pod myszką** — Dismantle rozpoznaje tekst na ekranie (OCR) i rozjaśnia **linię**,
  **zdanie** albo **akapit** pod kursorem. Działa w każdym programie: przeglądarka, Claude,
  PDF-y, Word, slajdy, skany, wideo. Gdy pod kursorem nie ma tekstu, pokazuje zwykły prostokąt;
  gdy przesuniesz kursor na margines, zostaje ostatni fragment. Po przewinięciu strony
  podświetlenie samo przeskakuje na tekst pod kursorem (po ok. 0,5 s).
- **Element pod myszką** — jasny zostaje element interfejsu pod kursorem: akapit, obrazek,
  tabela, komórka, punkt listy, przycisk, panel. Granice podaje Windows przez UI Automation
  (to samo, z czego korzystają czytniki ekranu), więc są dokładne co do piksela. Kółko z prawym
  Ctrl przechodzi do większego / mniejszego elementu (komórka → wiersz → tabela), strzałki — do
  sąsiedniego (gdy sąsiada nie ma, do sąsiada poziom wyżej). Działa w przeglądarkach (Brave,
  Chrome, Edge), aplikacjach na Electronie (Claude, VS Code), Wordzie i większości programów
  Windows; w programach bez dostępności (część gier, niektóre PDF-y) pokaże zwykły prostokąt.
- **Aktywne okno** — jasne tylko okno, w którym pracujesz.

### Jak działa rozpoznawanie tekstu

- Używa wbudowanego OCR Windows (język polski, jeśli jest zainstalowany) — **wszystko dzieje się
  lokalnie**, nic nie jest wysyłane do internetu.
- Rozpoznawany jest pas ekranu na całą szerokość monitora i ok. 1100 px wysokości wokół kursora
  (ok. 0,15 s). Ruch myszy
  w tym obszarze nie wymaga ponownego OCR; nowy OCR rusza, gdy kursor wyjedzie dalej, gdy
  przewiniesz stronę albo gdy zmieni się tekst obok podświetlenia. Drobne animacje (kręciołek,
  zegar, migający kursor) nie uruchamiają OCR, żeby oszczędzać procesor.
- Akapity i zdania są wyliczane z położenia linii i interpunkcji. Koniec zdania to `.`, `!`, `?`
  albo `…`, chyba że to skrót („np.”, „m.in.”, „dr”, „tab.”, „s.”), inicjał („J.”), numer punktu
  na początku wiersza albo dalej jest mała litera lub liczba („s. 15”). Zdanie kończy się też przed
  punktem listy (rozpoznawana jest także sama kropka „•” obok tekstu) i na twardym złamaniu wiersza
  (nagłówek, punkt listy bez kropki). Przy nietypowym układzie (tabele, kilka kolumn blisko siebie)
  może się czasem pomylić.
- Podświetlone zdanie nie przeskakuje na sąsiednie przy drobnym drganiu myszy — zmienia się
  dopiero, gdy kursor wyjedzie poza nie.
- Przyciemnienie jest wyłączone ze zrzutów ekranu i udostępniania ekranu (inaczej OCR
  widziałby je zamiast tekstu). Efekt uboczny: na zrzutach ekranu (Win+Shift+S) i podczas
  udostępniania ekranu przyciemnienia nie widać.
- Diagnostyka: `Dismantle.exe --ocr-debug X Y FOLDER` zapisuje obrazek z zaznaczonymi liniami,
  akapitami i zdaniem w punkcie (X, Y) oraz raport z podziałem każdego akapitu na zdania;
  `Dismantle.exe --uia-debug X Y FOLDER` — łańcuch elementów UI Automation pod punktem.
- Strona testowa z trudnymi przypadkami (skróty, listy, tabela, obrazek): `tests/test-page/index.html`
  (`python -m http.server 8765 --directory tests/test-page`).

## Ustawienia i profile

Najwygodniej przez okno ustawień. Wszystko trafia do pliku
`%APPDATA%\Dismantle\config.json` (w oknie ustawień: przycisk *Otwórz config.json*), który można też edytować ręcznie.
Zmiany są wczytywane od razu po zapisaniu pliku. Jeśli w pliku jest błąd,
Dismantle pokaże powiadomienie i zostanie przy poprzednich ustawieniach.

Kolejność profili na liście = numer skrótu (pierwszy profil to Prawy Ctrl+1).

Wymiary są w pikselach logicznych (przy skalowaniu 125% wartość 100 = 125 px na ekranie).

| Pole profilu | Znaczenie | Przykład |
|---|---|---|
| `name` | nazwa | `"Linijka"` |
| `mode` | `Spotlight` (prostokąt), `Ruler` (linijka), `Text` (tekst pod myszką), `Element` (element pod myszką), `ActiveWindow` | `"Ruler"` |
| `textUnit` | tryb tekstu: `Line` (linia), `Sentence` (zdanie), `Paragraph` (akapit) | `"Paragraph"` |
| `textPadding` | tryb tekstu i elementu: margines wokół podświetlonego tekstu / elementu | `6` |
| `width`, `height` | rozmiar jasnego fragmentu | `760`, `200` |
| `offsetX`, `offsetY` | przesunięcie względem kursora (np. żeby kursor nie zasłaniał tekstu) | `0`, `-40` |
| `cornerRadius` | zaokrąglenie rogów | `18` |
| `feather` | szerokość miękkiej krawędzi (0 = ostra) | `28` |
| `dimColor` | kolor przyciemnienia | `"#000000"` |
| `dimOpacity` | siła przyciemnienia 0–1 | `0.72` |
| `borderColor` | kolor obwódki i poświaty | `"#5AB4FF"` |
| `borderWidth` | grubość obwódki (0 = brak) | `2` |
| `borderOpacity` | krycie obwódki 0–1 | `0.9` |
| `glow` | zasięg poświaty wokół fragmentu (0 = brak) | `14` |
| `smoothing` | płynność ruchu w sekundach (0 = natychmiast) | `0.07` |
| `deadZone` | o ile pikseli musi ruszyć się mysz, zanim ruszy prostokąt | `3` |
| `axisLock` | `None`, `Vertical` (tylko pion), `Horizontal` | `"None"` |
| `monitors` | `All` (wszystkie) albo `CursorMonitor` (tylko ten z kursorem) | `"All"` |
| `rulerSpan` | szerokość linijki: `ActiveWindow`, `WindowUnderCursor`, `Monitor` | `"ActiveWindow"` |

Ustawienia ogólne:

| Pole | Znaczenie |
|---|---|
| `activeProfile` | nazwa aktywnego profilu |
| `dismantleKey` | klawisz Dismantle: `RightCtrl`, `RightShift`, `Apps`, `ScrollLock`, `Pause`, `Insert`, `F13`…`F24` |
| `holdDelayMs` | po ilu ms przytrzymanie działa jak „zerknięcie” (domyślnie 300) |
| `fadeMs` | czas płynnego pojawiania się / znikania |
| `startEnabled` | czy włączać przyciemnianie od razu po starcie |
| `showOsd` | czy pokazywać krótkie podpowiedzi na dole ekranu |

> Jeśli masz włączony filtr kolorów „Skala szarości” w Windowsie, kolory
> przyciemnienia i obwódki będą widoczne jako odcienie szarości.

Dziennik błędów: `%APPDATA%\Dismantle\dismantle.log`.

## Plan

1. ✅ Rdzeń: nakładka GPU, prostokąt / linijka / aktywne okno, wygląd, płynny ruch,
   blokada osi, przypinanie, klawisz Dismantle, profile w JSON, zasobnik, wiele monitorów.
2. ✅ Okno ustawień z podglądem na żywo, rozciąganie fragmentu myszą.
3. ✅ Tekst pod myszką: linia / zdanie / akapit (OCR Windows), przechodzenie strzałkami;
   ✅ element pod myszką (UI Automation).
4. Wiele przypiętych okienek, timer Pomodoro, rozmycie tła.

## Struktura kodu

```
src/Dismantle/
  Program.cs              start, jedna instancja
  DismantleApp.cs         łączy wszystko: zasobnik, akcje, przebudowa nakładki
  Config/                 profile i config.json (wczytywanie, zapis, podgląd zmian)
  Core/FocusController.cs logika: co ma być jasne, wygładzanie, blokada osi
  Core/Geometry.cs        prostokąty, monitory
  Rendering/Overlay.hlsl  shader: przyciemnienie, zaokrąglone rogi, miękka krawędź, obwódka
  Rendering/              okna nakładki i wątek renderujący (Direct3D 11 + DirectComposition)
  Input/                  haki klawiatury i myszy, klawisz Dismantle
  UI/                     podpowiedzi na ekranie, ikona
  UI/Settings/            okno ustawień (WPF, motyw Fluent z Windows 11)
  Text/                   tekst pod myszką: zrzut ekranu, OCR, linie → akapity → zdania, wątek w tle
  Element/                element pod myszką: UI Automation, łańcuch elementów, sąsiedzi
  Assets/Dismantle.ico    ikona programu
build/
  package.ps1             paczki do rozesłania (exe z wbudowanym .NET, zip, instalator)
  installer.iss           instalator Inno Setup
  make-icon.ps1           generuje ikonę
.github/workflows/release.yml   wydanie na GitHubie po tagu v*
```
