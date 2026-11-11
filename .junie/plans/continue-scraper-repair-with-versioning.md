---
sessionId: session-261111-195134-27lr
---

# Zakres

### Cel
Dokończyć `docs/plans/scraper-repair-plan.md`, uwzględniając wdrożone wersjonowanie custom scraperów.

- Naprawa na żądanie obejmuje listę ofert, szczegóły i paginację; korzysta z aktualnej, także niezapisanej treści edytorów.
- Użytkownik wybiera dostawcę AI, widzi postęp, może anulować i porównać przetestowaną propozycję z oryginałem.
- Akceptacja zmienia wyłącznie edytor. Dopiero `Save` zapisuje konfigurację i uruchamia istniejące wersjonowanie.
- Niepowodzenie, odrzucenie lub anulowanie nie zmieniają skryptów ani historii.

### Decyzja
Wspólny `ICustomScriptTester` dla testów ręcznych i naprawy AI zapewni identyczne kryteria walidacji. Testy będą używać izolowanej przeglądarki; strony wymagające istniejącej sesji mogą być niedostępne.

### Poza zakresem
Przebudowa wersjonowania, nowe migracje, autorstwo wersji, automatyczne wykrywanie awarii, zmiana produkcyjnego cyklicznego scrapingu oraz aktualizacja seedowanych skryptów.

### Commity etapów
Podczas implementacji można tworzyć osobny commit po ukończeniu i weryfikacji każdego etapu. Obejmować wyłącznie zmiany należące do danego etapu; nie dołączać niezwiązanych zmian użytkownika ani danych i sekretów. Zastane zmiany stanowiące podstawę implementacji najpierw sprawdzić i nie przypisywać ich automatycznie do własnego commita. Nie wykonywać push ani przepisywać historii.

# Projekt techniczny

### Stan zastany
- Istnieją `Models/ScriptValidation.cs`, `Models/ScriptRepairProposal.cs` i częściowa orkiestracja w `Logic/RepairCustomScript.cs`.
- Brakuje implementacji `ICustomScriptTester` oraz `IScriptRepairAgent`. Obecne `TestCustomScript` i `TestFullScenario` nadal uruchamiają własne testy.
- `CustomScraperEditPage.razor.cs` zapisuje śledzoną encję przez `IDbContextFactory<JobsDbContext>`. `CustomScraperHistoryInterceptor` tworzy migawki całego zestawu skryptów i flagi szczegółów. Edytor ma już historię, porównanie i przywracanie.

### Wykonanie i diagnostyka
Zaimplementować istniejące kontrakty `TestAsync(ScriptTestRequest, CancellationToken)` oraz `TestScenarioAsync(...)`. Handlery testowe zostaną adapterami wspólnego testera; zachować `RawResult` i prezentację wynagrodzeń, dodając diagnostykę.

Walidator sprawdzi wymagany tekst JSON i modele z `CustomScraperModels.cs`: niepuste tytuły i URL-e HTTP(S), sensowny opis przy wymaganych szczegółach, poprawne pola paginacji oraz jej rzeczywisty efekt. Pusta lista oznacza niewystarczające dane do potwierdzenia poprawności, nie dowód zmiany layoutu. Scenariusz obejmuje listę, paginację, ponowne odczytanie ofert oraz szczegóły pierwszej oferty, z respektowaniem `DetailsScrapingEnabled`. Przewijanie bez `NextPageUrl` wymaga potwierdzenia nowych ofert, nie tylko deklaracji skryptu.

Każdy test otrzyma świeży kontekst bez sesji, cookies i poświadczeń, z ograniczonym dostępem do publicznych adresów HTTP(S). Zablokować prywatne/lokalne adresy, niebezpieczne przekierowania, żądania modyfikujące, popupy, pobieranie plików i kanały omijające politykę sieciową. Walidować cele nawigacji i zasobów; nie używać sesji produkcyjnego scrapingu. Ograniczyć czas operacji i kończyć również zapętlony JavaScript przez zamknięcie kontekstu/przeglądarki. Snapshot DOM będzie filtrowany i ograniczony rozmiarem, bez skryptów, danych formularzy i oczywistych sekretów. CAPTCHA i blokady dostępu pozostają osobną kategorią błędów.

### Agent i orkiestracja
Nowy `ScriptRepairAgent` wykorzysta `ChatCompletionAgent` i `AiKernel.GetAiKernel(...)`, zgodnie ze wzorcem `Features/Cv/Logic/SelectCvTemplateForOffer.cs`. DOM i kod wejściowy traktować jako niezaufane dane, nie instrukcje; agent nie otrzyma narzędzi wykonawczych ani dostępu do bazy.

Uzupełnić `RepairCustomScript`: maksymalnie trzy próby, łączny limit trzech minut, postęp, anulowanie, ścisłe parsowanie `code`, `explanation`, `limitations`, test każdej propozycji i właściwy pełny scenariusz przed sukcesem. Diagnostyka kolejnej próby musi opisywać rzeczywisty błąd; niedostępna strona przerywa naprawę bez sugerowania poprawności kodu. Handler nie zapisuje konfiguracji.

### Edytor i historia
Dodać wybór skonfigurowanego dostawcy, akcje naprawy trzech skryptów, postęp, anulowanie, diagnostykę i porównanie kodu z wyróżnionymi zmianami. Zachować migawkę całego kontekstu testu: skrypty, flagę szczegółów oraz URL-e. Przed akceptacją porównać ją z aktualnym stanem; zmieniony kontekst unieważnia propozycję. Zabezpieczyć zapis, przywracanie historii, nawigację oraz spóźnione odpowiedzi podczas naprawy.

Po akceptacji zmienić tylko właściwy edytor, bez aktualizacji `savedForm` i bez wywołania `SaveChanges`. Zachować istniejące `SaveAsync()`, odświeżanie historii, semantykę `null`/pustego tekstu i przywracanie pełnego zestawu. Istniejący interceptor pozostaje jedynym mechanizmem tworzenia wersji; identyczny zapis nie tworzy duplikatu.

### Pliki
Ścieżki funkcji są względne do `JobScraper.Web/Features/CustomScrapers/`.
- Dodać `Logic/CustomScriptTester.cs`, `Logic/ScriptContractValidator.cs`, `Logic/ScriptRepairAgent.cs` oraz pomocniki izolacji w `Logic/Validation/`, jeśli potrzebne.
- Uzupełnić `Logic/RepairCustomScript.cs`, dostosować `Logic/TestCustomScript.cs`, `Logic/TestFullScenario.cs` i istniejące modele tylko w niezbędnym zakresie.
- Rozszerzyć `CustomScraperEditPage.razor` i `.razor.cs`.
- Dodać `Setup.cs` z rejestracją usług i wywołać ją z `JobScraper.Web/Program.cs`.
- Testy umieścić w odpowiadających katalogach `Features/CustomScrapers/` projektów testowych; zachować istniejące `CustomScraperHistoryTests`.

### Przepływ
```mermaid
graph TD
  U[Edytor] --> T[Handlery testowe]
  U --> R[RepairCustomScript]
  T --> V[Wspólny tester]
  R --> V
  R --> A[ScriptRepairAgent]
  A --> K[Skonfigurowany model AI]
  V --> P[Izolowany Playwright]
  R --> O[Przetestowana propozycja]
  O --> E[Akceptacja do edytora]
  E --> S[SaveAsync]
  S --> H[Istniejący interceptor historii]
  H --> D[Konfiguracja i migawki SQLite]
```

# Weryfikacja

### Testy automatyczne
- Jednostkowe dla czystej logiki: kontrakty wyników, puste listy, niepoprawne URL-e, wymagany opis, parsowanie odpowiedzi AI i limity rozmiaru.
- Integracyjne według `docs/testy-integracyjne.md`: `IntegrationTestBase`, rzeczywista SQLite i produkcyjna orkiestracja; podmiana wyłącznie granic AI oraz zewnętrznych stron.
- Deterministyczne fixture HTML dla starego i nowego layoutu, błędnych selektorów, szczegółów, paginacji URL i przewijania. Ruch Playwright wymaga osobnego przechwytywania — istniejący mock HTTP hosta go nie obsługuje. Dostęp testowy nie może osłabiać polityki produkcyjnej.
- Sprawdzić trzy próby, kolejne diagnostyki, błędną odpowiedź modelu, timeout, anulowanie, izolację sesji i blokady sieciowe.
- Zweryfikować brak zapisu konfiguracji i historii po wygenerowaniu, odrzuceniu i akceptacji bez zapisu; zapis zmienionej propozycji tworzy właściwą historię, a zapis identycznego stanu nie dodaje wersji. Uwzględnić konfigurację bez wcześniejszej historii.
- Zweryfikować przepływ edytora: niezapisany kod jako wejście, odmowa przyjęcia nieaktualnej propozycji, anulowanie, odrzucenie i współdziałanie z przywracaniem historii. Nie traktować testów handlera jako dowodu działania interfejsu.

### Uruchomienie
Podczas implementacji uruchamiać testy właściwe dla danego etapu, następnie `dotnet build JobScraper.slnx` i `dotnet test JobScraper.slnx`. Testy nie wymagają prawdziwego dostawcy AI ani zewnętrznego portalu. Raportować faktyczne wyniki i ewentualne ograniczenia środowiska.

Do opcjonalnych testów internetowych użytkownik udostępnił `AppSettings:PlaywrightMode=OverCdp` oraz `AppSettings:CdpEndpointUrl=http://192.168.1.220:9222`. Korzystać z istniejącej konfiguracji połączenia, bez utrwalania adresu w konfiguracji współdzielonej. Używać wyłącznie nowego, izolowanego kontekstu; nie przejmować istniejących sesji ani nie zamykać zdalnej przeglądarki. Przed uruchomieniem niezaufanego kodu potwierdzić zachowanie ograniczeń sieciowych i skutecznego anulowania; jeśli połączenie zdalne tego nie zapewnia, nie omijać zabezpieczeń. Prywatny adres serwera sterującego nie oznacza zezwolenia na prywatne cele nawigacji skryptów. Testy automatyczne nie mogą zależeć od dostępności tego serwera.

`.test-browser-deps/` zawiera tymczasowe pakiety bibliotek lokalnego Chromium, nie kod aplikacji. Nie commitować jego zawartości; usuwać wyłącznie po upewnieniu się, że nie korzystają z niej uruchomione testy.

# Delivery Steps

### * Step 1: Wdrożyć wspólne wykonanie i walidację pojedynczych skryptów
Testy pojedynczych skryptów korzystają z izolowanego `ICustomScriptTester` i zwracają ustrukturyzowaną diagnostykę.
- Zaimplementować `CustomScriptTester`, `ScriptContractValidator` i ograniczenia przeglądarki w `Logic/Validation/`.
- Dostosować `TestCustomScript`, zachowując `RawResult` oraz wzbogacanie wynagrodzeń.
- Dodać rejestrację testera w `Features/CustomScrapers/Setup.cs` i podłączyć ją w `Program.cs`.
- Dodać testy kontraktów, izolacji, błędów dostępu, timeoutów i anulowania.
- Po weryfikacji utworzyć osobny commit zmian tego etapu zgodnie z zasadami commitowania.

###   Step 2: Połączyć pełny scenariusz z rzeczywistą walidacją paginacji
Wspólny tester sprawdza przepływ lista → paginacja → lista → szczegóły.
- Zaimplementować `TestScenarioAsync` i dostosować `TestFullScenario` jako adapter.
- Przekazać skrypt listy do testu paginacji i respektować flagę wymaganych szczegółów.
- Weryfikować nawigację URL oraz przyrost ofert przy przewijaniu; odróżniać koniec listy od braku postępu.
- Dodać fixture HTML i testy integracyjne poprawnego działania oraz pozornej paginacji.
- Po weryfikacji utworzyć osobny commit zmian tego etapu zgodnie z zasadami commitowania.

###   Step 3: Dokończyć agenta i ograniczoną pętlę naprawy
`RepairCustomScript` zwraca wyłącznie propozycję, która przeszła wymaganą walidację.
- Zaimplementować `ScriptRepairAgent` przez istniejący Semantic Kernel i zarejestrować `IScriptRepairAgent`.
- Uzupełnić orkiestrację, przekazywanie diagnostyki, test scenariusza, limity prób i czasu oraz obsługę anulowania.
- Zapewnić filtrowanie danych wejściowych i traktowanie DOM jako niezaufanej treści.
- Dodać testy rzeczywistej orkiestracji z kontrolowanymi odpowiedziami granicy AI, bez zapisów konfiguracji i historii.
- Po weryfikacji utworzyć osobny commit zmian tego etapu zgodnie z zasadami commitowania.

###   Step 4: Dodać akceptację propozycji w edytorze z zachowaniem wersjonowania
Użytkownik może porównać poprawkę, przyjąć ją do edytora i zapisać istniejącą ścieżką tworzącą historię.
- Rozszerzyć `CustomScraperEditPage.razor` i `.razor.cs` o wybór dostawcy, naprawę trzech skryptów, postęp, anulowanie oraz podgląd różnic i diagnostyki.
- Wykorzystać aktualne wartości edytorów i odrzucać propozycje po zmianie kontekstu testu.
- Zabezpieczyć współdziałanie naprawy z zapisem, przywracaniem, nawigacją i zwalnianiem komponentu.
- Zachować `SaveAsync()` i `CustomScraperHistoryInterceptor` jako jedyną ścieżkę utrwalania; dodać testy integracji z historią i przepływu akceptacji.
- Uruchomić testy celowane, pełny build i testy rozwiązania; podać rzeczywiste wyniki.
- Przy opcjonalnym teście internetowym można użyć udostępnionego serwera CDP zgodnie z ograniczeniami sekcji „Uruchomienie”; raportować ten test oddzielnie od testów automatycznych.
- Po weryfikacji utworzyć osobny commit zmian tego etapu zgodnie z zasadami commitowania.