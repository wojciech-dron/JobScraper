# Podsumowanie do kontynuacji

## Cel

Naprawić custom scraper `JustJoinIt` dla listy ofert:

`https://justjoin.it/job-offers/remote/net?employment-types=b2b&experience-levels=mid,senior&with-salary=yes&sortBy=published`

Użytkownik chce korzystać z wbudowanej funkcji **AI Repair**. Nie podmieniać ręcznie skryptu przed prawidłową walidacją i akceptacją propozycji.

## Stan na koniec sesji

- Ostatni commit sprawdzony: `7d03eb7` (`Próba naprawiania custom scrapera`). Poprawiał obsługę izolowanej walidacji zasobów, ale nie obsługiwał przekierowania HTTP 308 w trybie offline.
- Przyczyną wcześniejszego `ERR_INTERNET_DISCONNECTED` było przekazanie odpowiedzi 308 do Chromium. Izolowana przeglądarka (`Offline=true`) próbowała sama otworzyć adres z nagłówka `Location`, omijając zwalidowany transport.
- Kod w `IsolatedScriptPage` obsługuje teraz przekierowania wewnątrz izolowanego routingu: pobiera każdy kolejny URL przez `IPublicPageTransport`, ponownie waliduje go jako publiczny HTTP(S) i ogranicza łańcuch do 10 przekierowań.
- W obsłudze `FrameNavigated` wewnętrzny URL `chrome-error://` nie jest już zgłaszany jako próba niedozwolonej nawigacji.
- Tymczasowy test z rzeczywistym URL-em JustJoinIT przeszedł przez `CustomScriptTester` i transport aplikacji po poprawce. Test tymczasowy został usunięty; w testach repozytorium pozostał deterministyczny test przekierowania 308 z transportem fixture.
- Puppeteer otworzył publiczną stronę i potwierdził przekierowanie do adresu kanonicznego. Narzędzie Puppeteer z sesji agenta nie może połączyć się z lokalnym hostem aplikacji, dlatego nie wykonano kliknięcia UI z tej przeglądarki.

## Najnowszy test użytkownika

Najnowszy wynik pokazuje, że naprawa **dotarła do AI i uzyskała odpowiedź do próby 1**. Bieżący skrypt nadal zwraca pustą listę. Propozycja AI nie przeszła walidacji: podczas jej testowania pojawiły się niedozwolone żądanie inne niż GET oraz limit 100 żądań. Handler przerwał dalsze próby, ponieważ strona została oznaczona jako niedostępna. Nie zaakceptowano ani nie zapisano propozycji.

Dokładny wynik UI zapisano osobno w `CONTINUATION_TEST_CAPTURE.md`.

## Zapis logów

- Wyniki przeszukania logów są w `CONTINUATION_LOGS.md`.
- W `Data/logs/logs20261201.log` znaleziono ostrzeżenie ze zwykłego scrapowania z `2026-12-01T21:18:54Z`: `PlaywrightException` / `TypeError: Cannot read properties of null (reading 'querySelector')`, z lokalizacją `CustomListScraper.cs:43`. Nie jest to wpis z AI Repair.
- W `Data/logs` nie znaleziono wpisów `RepairCustomScript` ani logu dostawcy odpowiadającego najnowszemu wynikowi UI. Handler nie zapisuje obecnie do logów błędów walidacji strony bazowej ani testu propozycji.

## Weryfikacja kodu

- `CustomScriptScenarioTests`, `RepairCustomScriptTests` i `PublicNetworkPolicyTests`: **57 testów zaliczonych**.
- Kompilacja rozwiązania: sukces.
- Analiza Rider zmienionych plików: bez błędów; `git diff --check`: czysto.
- Wcześniejszy historyczny test dostawcy `MAIN` zwrócił `401 invalid_api_key`; najnowszy wynik z `Attempt 1` wskazuje, że w aktualnym teście dostawca odpowiedział. Nie zakładać, że cała naprawa jest już poprawna — propozycja nie przeszła walidacji.

## Filtrowanie ruchu — wdrożone 2026-12-02

- Zwykła przeglądarka zarejestrowała **189 wpisów zasobów** dla listy: m.in. 81 skryptów, 49 inicjowanych przez `link`, 21 `fetch`, 19 obrazów i 6 `beacon`. Beacony obejmowały hosty `analytics.tiktok.com`, `analytics-ipv6.tiktokw.us` i `stats.g.doubleclick.net`; nie są potrzebne do DOM ofert.
- Kontrola strony na żywo po załadowaniu: tytuł wskazał 108 ofert; po usunięciu z DOM arkuszy stylów i obrazów liczba linków ofert pozostała 86. To kontrola post-renderu w zwykłej przeglądarce, nie pełny test izolowanego transportu ani walidacja skryptu AI.
- `IsolatedScriptPage` pomija przed licznikiem obrazy, media, fonty, arkusze stylów, manifesty, ping/beacon i rozpoznane zasoby analityczne. Nawigacje do ramek również nie zużywają limitu. Pominiecie oznacza lokalne przerwanie trasy — te zasoby nie są pobierane przez transport.
- Nawigacje główne i pozostałe żądania nadal przechodzą przez `PublicNetworkPolicy`, transport z walidacją DNS/adresów i dotychczasowe limity. Nie-GET nadal jest zgłaszany jako błąd, z wyjątkiem typu `ping` używanego przez beacon; test sprawdza również, że POST do `/collect` nadal jest blokowany. Diagnostyka nie ujawnia query string ani body.
- Test scenariuszowy ładuje po 110 obrazów i arkuszy stylów na każdej z dwóch stron; potwierdza listę, paginację i szczegóły, a transport obsługuje wyłącznie trzy nawigacje potrzebne do scenariusza.
- Testy integracyjne `JobScraper.IntegrationTests.Features.CustomScrapers`: **53 zaliczone**. `git diff --check`: czysto. Budowanie projektów testowych zakończyło się sukcesem; pojawiły się wcześniejsze ostrzeżenia w innych miejscach rozwiązania.
- Nie uruchamiano ponownie AI Repair na żywym JustJoinIt. Nie zaakceptowano ani nie zapisano propozycji i nie zmieniano rekordu ani seedowego skryptu.

## Walidacja na żywym JustJoinIt — nadal potrzebna

- Testy deterministyczne potwierdzają poprawę filtrowania oraz scenariusz lista → paginacja → szczegóły na fixture. Nie potwierdzają jeszcze działania aktualnego DOM-u JustJoinIt ani zgodności propozycji modelu z zapisanym skryptem.
- Nie należy obniżać zabezpieczeń GET/SSRF ani zwiększać limitu. Propozycję AI można zaakceptować/zapisać dopiero po pozytywnej walidacji w aplikacji i zgodzie użytkownika.

## Następne kroki

1. W aplikacji ponownie uruchomić **Napraw z AI** dla `JustJoinIt` i sprawdzić walidację listy oraz scenariusz lista → paginacja → szczegóły.
2. Jeśli walidacja nadal zgłosi blokadę, użyć bezpiecznej diagnostyki (`method`, `resource`, host, ograniczona ścieżka) i nie zapisywać query stringów ani body.
3. Nie akceptować ani nie zapisywać propozycji przed pozytywną walidacją i zgodą użytkownika; nie zmieniać ręcznie `CustomScraperConfigs` ani seedowego skryptu.
