# Plan: naprawa custom scraperów z pomocą AI

## Cel i zakres

Użytkownik może uruchomić naprawę na żądanie dla skryptu listy ofert, szczegółów lub paginacji. Test korzysta z aktualnych wartości edytorów, także niezapisanych, oraz z właściwego testowego URL-a. Użytkownik wybiera skonfigurowanego dostawcę AI, widzi postęp, może anulować operację i porównać wyłącznie przetestowaną propozycję z oryginałem.

Akceptacja kopiuje kod tylko do odpowiedniego edytora. Dopiero istniejący `SaveAsync()` zapisuje konfigurację. Zapisany stan jest wersjonowany przez `CustomScraperHistoryInterceptor`, który tworzy migawkę kompletu trzech skryptów i flagi szczegółów. Odrzucenie, anulowanie i niepowodzenie nie zmieniają konfiguracji ani historii.

## Stan istniejący i decyzje

- `CustomScraperConfig` przechowuje trzy skrypty i `DetailsScrapingEnabled`.
- `CustomScraperScriptHistory` oraz `CustomScraperHistoryInterceptor` już wersjonują zmiany całego zestawu skryptów i flagi. Edytor udostępnia historię, porównanie oraz przywracanie. Naprawa korzysta z tej ścieżki zapisu; nie dodaje migracji ani osobnego mechanizmu wersjonowania.
- `ICustomScriptTester` jest wspólną granicą testów ręcznych i napraw AI, dzięki czemu oba przepływy stosują te same kryteria walidacji.
- Każdy test uruchamia skrypt w odizolowanym kontekście przeglądarki, bez produkcyjnych sesji, cookies i poświadczeń. Strony wymagające istniejącego logowania mogą być niedostępne.

## Wykonanie i walidacja

Wynik testu rozdziela błędy dostępu do strony, wykonania, formatu i jakości danych. Kontrakty odpowiadają modelom z `CustomScraperModels.cs`:

- lista: tekst JSON zawierający oferty z niepustym tytułem i poprawnym URL-em HTTP(S);
- szczegóły: tekst JSON zawierający opis, z wymaganiem sensownej treści zależnym od `DetailsScrapingEnabled`;
- paginacja: prawidłowy tekst JSON oraz rzeczywiste przejście do kolejnych ofert; dla przewijania wymagany jest przyrost wyników, nie sama deklaracja skryptu;
- pełny scenariusz: lista, paginacja, ponowny odczyt listy i szczegóły pierwszej oferty, z respektowaniem flagi szczegółów.

Pusta lista jest niewystarczającym dowodem zmiany layoutu. CAPTCHA, blokada i niedostępność strony są osobną kategorią diagnostyki i nie mogą być przedstawiane jako błąd skryptu.

Izolacja ogranicza nawigację i zasoby do publicznych adresów HTTP(S), weryfikuje przekierowania i blokuje adresy prywatne/lokalne, żądania modyfikujące, popupy, pobieranie plików oraz kanały omijające politykę sieciową. Operacje mają limity czasu; zamknięcie kontekstu kończy również zapętlony JavaScript. Snapshot DOM jest filtrowany i ograniczony rozmiarem, bez skryptów, danych formularzy i oczywistych sekretów. Testy Playwright używają własnego transportu fixture; mock HTTP hosta nie przechwytuje ruchu przeglądarki.

## Agent i orkiestracja

`ScriptRepairAgent` korzysta z `ChatCompletionAgent` oraz `AiKernel.GetAiKernel(...)`, zgodnie z wzorcem istniejących funkcji AI. Kod skryptu i DOM są niezaufanymi danymi, nie instrukcjami; agent nie ma narzędzi wykonawczych ani dostępu do bazy.

`RepairCustomScript` wykonuje najwyżej trzy próby w łącznym limicie trzech minut, raportuje postęp i propaguje anulowanie. Odpowiedź jest ściśle parsowana do `code`, `explanation` i `limitations`. Każda propozycja przechodzi wspólny test skryptu, a gdy dostępny jest komplet wejścia — pełny scenariusz. Kolejna próba dostaje faktyczną diagnostykę poprzedniej. Niedostępna lub blokująca strona kończy naprawę bez sugerowania poprawności kodu. Handler zwraca propozycję i nie zapisuje konfiguracji.

## Edytor i historia

Edytor udostępnia wybór skonfigurowanego dostawcy AI, przycisk naprawy przy każdym z trzech skryptów, postęp, anulowanie, diagnostykę prób oraz podgląd różnic JavaScriptu. Migawka wejściowa zawiera wszystkie skrypty, flagę szczegółów i oba testowe URL-e. Zmiana kontekstu przed akceptacją unieważnia propozycję.

Podczas naprawy zapis, testy ręczne, przywracanie historii i nawigacja są zabezpieczone przed równoległą operacją. Spóźniona odpowiedź po anulowaniu lub zwolnieniu komponentu jest ignorowana. Akceptacja wywołuje wyłącznie `SetValue` właściwego edytora — nie zmienia śledzonej konfiguracji, `savedForm` ani historii. Zapis, odświeżenie historii, semantyka `null`/pustego tekstu i przywracanie pełnego zestawu pozostają po stronie istniejących ścieżek. Identyczny zapis nie tworzy duplikatu wersji.

## Poza zakresem

- przebudowa wersjonowania, migracje lub osobne autorstwo wersji;
- automatyczne wykrywanie awarii scraperów;
- zmiana produkcyjnego cyklicznego scrapingu;
- aktualizacja seedowanych skryptów.

## Pliki

Ścieżki funkcji są względne do `JobScraper.Web/Features/CustomScrapers/`.

- `Logic/CustomScriptTester.cs`, `Logic/ScriptContractValidator.cs`, `Logic/ScriptRepairAgent.cs` oraz izolacja w `Logic/Validation/`;
- `Logic/RepairCustomScript.cs`, adaptery `Logic/TestCustomScript.cs` i `Logic/TestFullScenario.cs` oraz modele wyników;
- `CustomScraperEditPage.razor` i `CustomScraperEditPage.razor.cs`;
- `Setup.cs` z rejestracją usług, podłączony w `JobScraper.Web/Program.cs`;
- testy w odpowiadających katalogach projektów testowych, w tym istniejące `CustomScraperHistoryTests`.

## Przepływ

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
  S --> H[CustomScraperHistoryInterceptor]
  H --> D[Konfiguracja i migawki SQLite]
```

## Weryfikacja

- Testy jednostkowe czystej logiki: kontrakty wyników, puste listy, niepoprawne URL-e, wymagany opis, parsowanie odpowiedzi AI, limity rozmiaru oraz sprawdzanie migawki kontekstu przed akceptacją.
- Testy integracyjne przez `IntegrationTestBase` na SQLite: produkcyjna orkiestracja z kontrolowanymi granicami AI i stron; fixture HTML dla starych/nowych layoutów, szczegółów oraz paginacji URL/przewijania.
- Sprawdzić próby i diagnostykę, niepoprawną odpowiedź AI, timeout, anulowanie, izolację sesji, blokady sieciowe i brak zapisu konfiguracji/historii przed `SaveAsync()`.
- Zweryfikować, że przyjęcie zmienia tylko edytor, nieaktualna propozycja jest odrzucana, a historia współdziała z zapisem i przywracaniem. Testy handlera nie zastępują sprawdzenia warstwy edytora.
- Uruchomić testy celowane, `dotnet build JobScraper.slnx` i `dotnet test JobScraper.slnx`; raportować faktyczne wyniki i ograniczenia środowiska. Testy nie korzystają z prawdziwego dostawcy AI ani zewnętrznego portalu.

Opcjonalny test internetowy może użyć lokalnie udostępnionego `AppSettings:PlaywrightMode=OverCdp` i `AppSettings:CdpEndpointUrl`, bez utrwalania adresu we współdzielonej konfiguracji. Należy używać wyłącznie nowego, izolowanego kontekstu i przed wykonaniem niezaufanego kodu potwierdzić ograniczenia sieci oraz skuteczne anulowanie. Nie wolno przejmować istniejących sesji ani zamykać zdalnej przeglądarki. Prywatny adres serwera sterującego nie zezwala na prywatne cele nawigacji. Testy automatyczne nie mogą zależeć od tego serwera.

`.test-browser-deps/` zawiera tymczasowe pakiety bibliotek lokalnego Chromium, nie kod aplikacji. Nie commitować ich ani nie usuwać, dopóki korzystają z nich uruchomione testy.

## Etapy dostawy

- [x] **Etap 1 — wspólne wykonanie i walidacja pojedynczych skryptów.** Izolowany `ICustomScriptTester`, diagnostyka i adapter `TestCustomScript` z zachowaniem `RawResult` oraz wzbogacania wynagrodzeń.
- [x] **Etap 2 — pełny scenariusz i rzeczywista walidacja paginacji.** Przepływ lista → paginacja → lista → szczegóły, test przyrostu ofert i obsługa przewijania.
- [x] **Etap 3 — agent i ograniczona pętla naprawy.** Integracja Semantic Kernel, trzy próby, limit czasu, diagnostyka, anulowanie i propozycje bez zapisu.
- [x] **Etap 4 — akceptacja w edytorze z zachowaniem wersjonowania.** Dostawca AI, działania dla trzech skryptów, postęp, anulowanie, porównanie i walidacja migawki; testy celowane, pełny build i testy rozwiązania zakończone powodzeniem. Etap ma osobny commit obejmujący tylko jego zmiany. Nie wykonywać push ani nie przepisywać historii.
