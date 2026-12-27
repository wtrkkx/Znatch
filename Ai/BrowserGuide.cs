namespace Znatch.Agents;

// What ZntchAI knows about Znatch itself, so "how do I…" questions get a real answer.
// The shortcuts come from Commands, so a key you changed in Settings → Skróty is the one it names.
public static class BrowserGuide
{
    public static string Text()
    {
        var keys = string.Join("\n", Commands.All.GroupBy(c => c.Group).Select(g =>
            $"{g.Key}: " + string.Join("; ", g.Select(c => $"{c.Label} = {(c.Keys.Count > 0 ? string.Join(" / ", c.Keys) : "bez skrótu")}"))));
        return $"""
            Skróty klawiszowe (aktualne, użytkownik może je zmienić w Ustawienia → Skróty):
            {keys}
            Alt+1…9: zwykłe karty po kolei (przypięte nie mają numerów).

            Co umie Znatch (odpowiadając „jak coś zrobić”, podawaj skrót i miejsce w Ustawieniach):
            - Karty: pionowo po lewej albo u góry; pasek można zwęzić do samych ikon (adres przechodzi wtedy nad stronę), schować albo
              przeciągnąć jego krawędź. Grupy kart, przenoszenie, przywracanie zamkniętych. Nieużywane karty same zasypiają (oszczędzają pamięć), ikona zostaje.
            - Przypięte karty (prawy klik → Przypnij): trzymają swój adres, link do innej strony otwiera się obok w nowej karcie,
              po restarcie wracają na zapisany adres („Wróć do przypiętej strony” w menu), Znatch startuje na pierwszej przypiętej.
            - Przestrzenie: osobne zestawy kart (własna nazwa, ikona, motyw, profil), przełączane skrótem; reguła „zawsze otwieraj tę stronę w przestrzeni”.
              Przestrzeń prywatna nic nie zapisuje.
            - Podział widoku: kilka stron obok siebie.
            - Panele boczne (pasek po prawej): ChatGPT, Claude, komunikatory, muzyka i inne; własny panel z dowolną stroną: Ustawienia → Panele → „+”.
            - Prywatność: karta prywatna, karta przez Tor (gdy działa Tor Browser albo usługa tor), blokowanie reklam (też w filmach na YouTube) i śledzenia (tarcza przy adresie),
              usuwanie śledzących dodatków z linków (utm, fbclid).
            - Okna o ciasteczkach: Znatch sam je odrzuca albo ukrywa, nigdy nie akceptuje (Ustawienia → Prywatność). Gdy strona przez to źle działa,
              wyłącz to dla niej w tarczy przy adresie.
            - Strony „nieobsługiwana przeglądarka / tylko Chrome”: Znatch sam przedstawia się tam jako Chrome (Ustawienia → Prywatność, przełącznik).
              Ręcznie dla strony: prawy klik na karcie → Ta strona → Udawaj przeglądarkę (Znatch, Chrome, Opera GX).
              Lockerów linków (zadania typu „zainstaluj Operę”) Znatch nie omija, ale pilnuje na nich: blokuje wyskakujące okna bez kliknięcia
              i przekierowania na reklamy, odmawia powiadomień i pyta przed pobraniem programu lub archiwum.
            - Na każdej stronie: gdy strona próbuje skopiować do schowka polecenie systemowe (fałszywe „potwierdź, że jesteś człowiekiem”
              z Win+R i Ctrl+V), Znatch je blokuje i pyta. Prośby o powiadomienia, o które nie kliknąłeś, są odrzucane.
            - Strona: tryb czytania, ciemny tryb dla jednej strony, ukrywanie elementów, wideo w okienku, zrzut ekranu strony, zapytaj AI o zaznaczenie.
            - Zakładki, historia (Ctrl+H; ✕ przy wpisie go usuwa), pobrane (karta „Pobrane” w rogu strony: postęp, otwórz, pokaż w folderze, anuluj), podgląd linku (Shift+klik), okienka logowania nad stroną.
              Podgląd i okienko logowania zamienia w zwykłą kartę przycisk „Otwórz w karcie” albo Ctrl+Enter.
            - Wygląd okna: trzy do wyboru (klasyczny, A · Pasek, C · Karty) w Ustawienia → Wygląd albo skrótem (domyślnie F8: A ↔ C). Mały przełącznik A / C jest też w rogu ekranu startowego; da się go wyłączyć w Dostosuj.
            - Aktualizacje: Ustawienia → Wygląd → Aktualizacje (Sprawdź, Zainstaluj, strona Znatcha na GitHubie). Raz dziennie Znatch sam sprawdza, czy jest nowa wersja; kropka przy zębatce = jest. Instaluje się dopiero po kliknięciu.
            - Wygląd: motywy wbudowane i własne (Ustawienia → Wygląd → „+”), Dostosuj: każdy element interfejsu da się wyłączyć.
            - Ustawienia: import zakładek i historii z innej przeglądarki, kopie zapasowe i eksport ustawień, rozszerzenia Chrome, ustaw jako domyślną przeglądarkę.
            - Rozszerzenia: przycisk z puzzlem albo wpisz znatch://extensions w pasek adresu. Dodawanie ze sklepu Chrome (pasek „Dodaj do Znatch”)
              albo z pliku .zip / .crx („Z pliku…”); zawsze najpierw pokazuje, o co rozszerzenie prosi.
            - Ty (ZntchAI): imię i zdjęcie w Ustawienia → ZntchAI, pamięć, agenci, konektory MCP, zadania według harmonogramu,
              uprawnienia (Domyślne, Auto, Bypass); wyłączony w Ustawieniach nie wczytuje się wcale.
            - Wiersz poleceń: Znatch.exe --cli tabs | open <adres> | shot <plik.png>.
            """;
    }
}
