# Plan: agent naprawiający skrypty scraperów

## Cel i zakres MVP

Dodać do edytora custom scraperów funkcję, która na żądanie użytkownika analizuje aktualny wygląd strony, proponuje poprawkę skryptu JavaScript i sprawdza ją przed wprowadzeniem do edytora.

MVP obejmie trzy rodzaje skryptów: **listę ofert, szczegóły oferty i paginację**. Użytkownik uruchamia naprawę ręcznie; automatyczne wykrywanie problemów można dodać w kolejnym etapie.

## Stan obecny

- `JobScraper.Web/Features/CustomScrapers/Models/CustomScraperModels.cs` definiuje **format wyników**, natomiast same skrypty są przechowywane w `CustomScraperConfig`.
- `CustomScraperEditPage` umożliwia edycję i testowanie trzech skryptów. Testy korzystają z Playwrighta przez `TestCustomScript` i `TestFullScenario`.
- Produkcyjne scrapery oczekują, że skrypt zwróci **tekst JSON**. Skrypt paginacji jest funkcją przyjmującą `pageNumber` i może również przewijać stronę.
- Aplikacja ma już integrację Semantic Kernel oraz agentów `ChatCompletionAgent`, więc nowy agent może używać istniejącej konfiguracji dostawców AI.

## Etapy implementacji

### 1. Kontrakt i diagnostyka

1. Zdefiniować wspólny wynik walidacji dla każdego typu skryptu: wynik surowy, błędy wykonania, błędy formatu oraz informacje o jakości danych.
2. Wydzielić z obecnych handlerów testowych logikę uruchamiania i walidacji, tak aby korzystały z niej zarówno edytor, jak i agent.
3. Rozróżniać awarię skryptu od problemu z dostępem do strony, np. timeoutu, CAPTCHA lub pustej listy ofert. Pusta lista powinna być sygnałem diagnostycznym, a nie samodzielnym dowodem zmiany layoutu.
4. Walidować kontrakty z `CustomScraperModels.cs`, w tym:
   - listę ofert z niepustym tytułem i poprawnym URL-em w próbie wyników;
   - obiekt szczegółów z sensownym opisem, gdy szczegóły są wymagane;
   - wynik paginacji oraz jej faktyczne działanie, również dla przewijania bez `NextPageUrl`.

### 2. Nowy agent naprawczy

1. Dodać w `Features/CustomScrapers/Logic` handler, np. `RepairCustomScript`, zgodny ze wzorcem `Mediator` i `ErrorOr<T>`.
2. Utworzyć dedykowanego `ChatCompletionAgent` korzystającego z `AiKernel.GetAiKernel(...)` oraz wybranego, skonfigurowanego dostawcy AI.
3. Przekazać agentowi:
   - typ skryptu, jego bieżącą treść i wymagany kontrakt wyniku;
   - wynik dotychczasowego testu;
   - ograniczony, przefiltrowany fragment aktualnego DOM po wyrenderowaniu strony przez Playwright;
   - URL testowy oraz informację o zachowaniu paginacji, jeśli jest dostępna.
4. Agent zwraca ustrukturyzowaną propozycję: kod, krótkie wyjaśnienie zmian i ewentualne ograniczenia. Orkiestracja po stronie aplikacji waliduje odpowiedź; treść strony traktowana jest jako dane, nie instrukcje.

### 3. Pętla naprawy i testowania

1. Uruchomić obecny skrypt i zebrać diagnostykę.
2. Poprosić agenta o poprawkę, a następnie uruchomić ją w odizolowanej sesji przeglądarki.
3. Sprawdzić format i jakość wyniku oraz, tam gdzie ma to zastosowanie, pełny scenariusz lista → paginacja → szczegóły.
4. W razie błędu przekazać agentowi diagnostykę i ponowić próbę, np. maksymalnie **trzy razy**, z limitem czasu i możliwością anulowania.
5. Przygotować czytelny wynik również wtedy, gdy strona jest niedostępna albo żadna próba nie przejdzie walidacji. Kod wygenerowany przez AI nie powinien w takiej sytuacji zastępować bieżącego skryptu.

Testy wygenerowanego JavaScriptu powinny używać odrębnego kontekstu bez istniejących sesji i danych uwierzytelniających, z ograniczeniami nawigacji i dostępu do sieci.

### 4. Interfejs i zapis

W `CustomScraperEditPage.razor` i code-behind:

- dodać przy każdym skrypcie przycisk **„Napraw z AI”**, wybór dostawcy oraz stan postępu i anulowanie;
- użyć aktualnej treści z edytora, również niezapisanej, oraz odpowiedniego URL-a testowego;
- pokazać różnice w kodzie, wyjaśnienie i wyniki walidacji;
- po akceptacji wstawić propozycję do edytora; istniejący przycisk **Save** zapisuje ją do bazy;
- przed zastąpieniem zawartości sprawdzić, czy użytkownik nie zmienił jej w trakcie pracy agenta.

Skrypty seedowane są zasobami osadzonymi i trafiają do bazy przez migracje. Naprawa w aplikacji aktualizuje konfigurację w bazie; włączenie poprawki do domyślnych zasobów repozytorium powinno być osobnym krokiem.

### 5. Testy i weryfikacja

- **Testy jednostkowe:** interpretacja odpowiedzi agenta, walidacja kontraktów, limit prób i obsługa błędów.
- **Testy integracyjne:** przykładowe strony HTML ze starym i nowym layoutem, w tym błędne selektory, szczegóły oraz paginacja oparta na URL-u i przewijaniu.
- **Testy UI/przepływu:** propozycja nie zmienia bazy przed zapisem; odrzucenie, anulowanie i równoczesna edycja zachowują bieżący kod.
- Uruchomić `dotnet build JobScraper.slnx` i `dotnet test JobScraper.slnx`, a następnie ręcznie sprawdzić co najmniej jeden rzeczywisty portal.

## Kryteria ukończenia MVP

Użytkownik może wskazać skrypt i URL, otrzymać **przetestowaną propozycję** od nowego agenta, porównać ją z oryginałem i zapisać po akceptacji. W razie niepowodzenia widzi przyczynę, a istniejący skrypt pozostaje dostępny.

## Kolejny etap: wykrywanie problemów

Po MVP można dodać obserwację wyników cyklicznego scrapingu: powtarzające się błędy, spadek liczby poprawnych ofert lub brak szczegółów oznaczałyby scraper jako wymagający uwagi i prowadziły do ręcznego uruchomienia naprawy.
