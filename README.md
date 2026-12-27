# Znatch

Mała, szybka i cicha przeglądarka na Windows. Strony wyświetla silnik Chromium (Microsoft WebView2), a całe okno jest natywne (WPF, .NET 10).

![Znatch, wygląd „A · Pasek”](docs/znatch.png)

## Pobieranie

Najnowszy instalator jest w [Releases](https://github.com/wtrkkx/Znatch/releases/latest): `Znatch-Setup-X.Y.Z.exe`. Nie wymaga uprawnień administratora.

![Instalator Znatch: biała linia spycha reklamy ze strony w miarę instalowania](docs/instalator.png)

Potrzebny jest Windows 11 albo Windows 10 w wersji 2004 lub nowszej (64-bit) z Microsoft Edge WebView2 Runtime. Windows 11 ma go od razu, a na starszym Windows 10 instalator podpowie, skąd go wziąć.

Instalator nie jest podpisany certyfikatem, więc Windows SmartScreen albo antywirus może pokazać ostrzeżenie. Sumę SHA-256 każdego pliku podaje GitHub na stronie wydania.

Zainstalowany Znatch raz dziennie pyta GitHuba o numer najnowszej wersji i pokazuje kropkę przy ustawieniach, gdy jest nowsza. Pobiera i instaluje ją dopiero, gdy klikniesz „Zainstaluj” w Ustawienia → Wygląd → Aktualizacje. Sprawdzanie można tam wyłączyć.

## Co umie

- **Karty** z boku albo u góry, grupy, przypięte karty z zapisanym adresem, podział widoku na kilka stron. Nieużywane karty zasypiają i oddają pamięć.
- **Przestrzenie**: osobne zestawy kart z własną nazwą, motywem i profilem.
- **Prywatność**: blokowanie reklam i śledzenia (EasyList, EasyPrivacy i własne reguły), także reklam w filmach na YouTube, odrzucanie albo ukrywanie okien o ciasteczkach (EasyList Cookie), usuwanie śledzących dodatków z linków, karty prywatne i karty przez Tor.
- **Ochrona** przed fałszywymi captchami, które każą wkleić polecenie do systemu, oraz przed reklamami i podejrzanymi plikami na stronach z „zadaniami do odblokowania linku”.
- **Panele boczne** z czatami, muzyką i dowolną własną stroną.
- **Rozszerzenia Chrome** ze sklepu albo z pliku `.zip` / `.crx`.
- **Trzy wyglądy okna** (F8 albo przełącznik na ekranie startowym), wbudowane i własne motywy, własne skróty klawiszowe.
- **ZntchAI**: asystent na własnym kluczu Claude API. Czyta strony i działa w osobnej karcie w tle, a płatności, wysyłanie formularzy i usuwanie domyślnie potwierdzasz sam. Wyłączony w ustawieniach w ogóle się nie ładuje.

## Twoje dane

Karty, historia, zakładki i ustawienia leżą na Twoim komputerze w `%LOCALAPPDATA%\Znatch`. Klucze API są w Menedżerze poświadczeń Windows. Odinstalowanie zostawia te dane na miejscu. Wpis z historii usuwa ✕ na liście z Ctrl+H (albo Shift+Delete), a historię z godziny, dnia, tygodnia albo całą Ctrl+Shift+Delete.

## Budowanie

Potrzebne: .NET 10 SDK, a do instalatora także Inno Setup 6.

```powershell
dotnet run
```

```powershell
.\build-installer.ps1
```

Okno instalatora to osobny mały program w `installer/ui`, a pliki i skróty układa pod spodem Inno Setup (`installer/Znatch.iss`). Z `ZNATCH_INSTALLER_TEST=1` powstaje instalator „ZnatchTest”, który nie rusza prawdziwego Znatch.

Testy uruchamia wersja Debug: pełny `Znatch.exe --smoke`, szybkie `Znatch.exe --smoke-looks a` (także `classic`, `c`, `switch`, `fixes`, `fixes2`, `tabs`, `history`, `cookies`, `youtube`). Ustaw wcześniej `ZNATCH_DATA` na pusty folder, żeby test nie działał na Twoich danych.

## Cudze części

Ikony marek pochodzą z [Simple Icons](https://simpleicons.org), a znaki towarowe należą do ich właścicieli. Listy blokowania EasyList i EasyPrivacy są pobierane z [easylist.to](https://easylist.to). Umiejętności w `.claude/skills` napisał [Emil Kowalski](https://github.com/emilkowalski/skills) (MIT, treść w `.claude/skills/LICENSE`).
