# Metryki i alerty dla JobScraper

## Podsumowanie

JobScraper ma już podstawową obserwowalność opartą na OpenTelemetry i Serilog. OpenTelemetry zbiera metryki HTTP aplikacji ASP.NET Core, klienta HTTP oraz runtime’u .NET, a eksportuje je przez OTLP. Brakuje natomiast metryk opisujących wynik najważniejszych operacji biznesowych: scrapowania ofert, przetwarzania AI, zadań TickerQ i testowania własnych scraperów.

Największy zwrot z instrumentacji dają:

1. wynik i czas każdego przebiegu scrapowania, rozbite na fazy i ograniczone kategorie źródeł;
2. sukcesy, błędy, opóźnienia i retry zadań w tle, w tym TickerQ;
3. wielkość oraz wiek kolejki ofert oczekujących na AI i wynik ich przetwarzania;
4. dostępność i opóźnienia SQLite, miejsce na dysku oraz stan połączenia z Playwright/CDP;
5. wyniki testowania custom scraperów i generowania PDF.

Alerty warto oprzeć na awariach i narastających opóźnieniach, a nie na samej liczbie nowych ofert — zerowy przyrost może być prawidłowy, gdy źródła nie opublikowały nowych ogłoszeń.

## Stan obecny

- [Modules/Logging/Setup.cs](../JobScraper.Web/Modules/Logging/Setup.cs) rejestruje `AddAspNetCoreInstrumentation()`, `AddHttpClientInstrumentation()` i `AddRuntimeInstrumentation()`. Konfiguruje też ślady ASP.NET Core i HTTP oraz eksport OTLP.
- [JobScraper.Web.csproj](../JobScraper.Web/JobScraper.Web.csproj) zawiera pakiety OpenTelemetry API, eksportera OTLP i instrumentacji ASP.NET Core, HTTP oraz runtime’u.
- [Modules/Mediator/Behaviours/LoggingBehaviour.cs](../JobScraper.Web/Modules/Mediator/Behaviours/LoggingBehaviour.cs) zapisuje czas zakończonych żądań Mediatora w logach. Nie emituje histogramu metryk; wyjątek przed końcem handlera nie trafia do tego logu jako zakończone żądanie. Nie należy rozbudowywać go o metryki ani dodawać nowego behavioru tylko po to, by instrumentować operacje biznesowe.
- [Features/JobOffers/Scrape/ScrapeHandler.cs](../JobScraper.Web/Features/JobOffers/Scrape/ScrapeHandler.cs) i [Features/AiSummary/Logic/AiSummaryJob.cs](../JobScraper.Web/Features/AiSummary/Logic/AiSummaryJob.cs) zapisują szczegółowe logi, ale nie emitują metryk biznesowych. Wyjątki w części etapów są przechwytywane i logowane, więc sam sukces zewnętrznego zadania nie wystarcza do wykrycia częściowego niepowodzenia.
- Brak jawnie zarejestrowanych custom `Meter`/instrumentów, metryk kolejki aplikacyjnej i endpointów health check. `Setup.cs` nie wywołuje `AddMeter(...)`, więc przy dodawaniu własnego `Meter` trzeba go podłączyć do pipeline’u metryk w OpenTelemetry.
- `OtelEndpoint` w [appsettings.json](../JobScraper.Web/appsettings.json) wskazuje domyślnie `http://localhost:4317`, a [compose.yaml](../compose.yaml) ustawia `OTELENDPOINT` na ten sam adres. W Compose nie ma kontenera kolektora OTLP, więc w typowym wdrożeniu kontener aplikacji będzie próbował wysyłać telemetrię do samego siebie. Należy wskazać osiągalny adres kolektora lub świadomie wyłączyć eksport w środowisku bez kolektora.
- Współbieżność TickerQ jest ustawiona na `1` w [Modules/Jobs/Setup.cs](../JobScraper.Web/Modules/Jobs/Setup.cs), a scrapowanie dodatkowo serializuje `ScrapeSemaphore`. Warto mierzyć oczekiwanie i timeout semafora, nie tylko czas samego zadania.
- Metryki HTTP nie opisują czasu obsługi kolejnych zdarzeń w interaktywnych obwodach Blazora. Jeśli ważna jest kondycja samej sesji użytkownika, potrzebny jest osobny pomiar obwodów.

## Spany i funkcja Trace w Seq

### Diagnoza na podstawie repozytorium

- Pipeline śladów istnieje: [Modules/Logging/Setup.cs](../JobScraper.Web/Modules/Logging/Setup.cs) rejestruje `AddAspNetCoreInstrumentation()`, `AddHttpClientInstrumentation()` i eksportuje ślady OTLP. OpenTelemetry nasłuchuje jednak custom source o nazwie `builder.Environment.ApplicationName`.
- W [ScrapeHandler.cs](../JobScraper.Web/Features/JobOffers/Scrape/ScrapeHandler.cs) i [AiSummaryJob.cs](../JobScraper.Web/Features/AiSummary/Logic/AiSummaryJob.cs) zadania tworzą spany przez `new Activity(...).Start()`. W repo nie ma `ActivitySource` ani wywołań `StartActivity()` na źródle dodanym przez `AddSource(...)`. W rezultacie te dwa spany zadań w tle nie są rejestrowane przez skonfigurowany provider OpenTelemetry i nie są eksportowane do Seq. Automatyczne spany HTTP/ASP.NET i klienta HTTP nadal mogą być eksportowane, jeśli osiągalny jest właściwy endpoint.
- Serilog ma włączone `IncludedData.TraceIdField` i `IncludedData.SpanIdField`. Gdy log powstaje wewnątrz aktywnego `Activity.Current`, sink dołącza do rekordu logu trace ID i span ID, co pozwala korelować logi. Sam rekord logu nie staje się jednak zdarzeniem-spanem z czasem trwania. Seq buduje widok spanów z eksportowanych spanów albo ze specjalnych rekordów Serilog zawierających `SpanStartTimestamp` — takich rekordów nie widać w kodzie aplikacji. Samo ustawienie `TracesEndpoint` sinka nie eksportuje automatycznie obiektów `Activity`.
- Repozytorium nie konfiguruje konkretnego endpointu Seq: `OtelEndpoint` ma wartość `http://localhost:4317`, a [compose.yaml](../compose.yaml) także wskazuje `localhost:4317` z protokołem `grpc`; nie definiuje przy tym Seq ani kolektora OTLP. W kontenerze `localhost` oznacza kontener aplikacji. Jeśli logi są widoczne w Seq, ich dostarczenie może być skonfigurowane poza repo lub przez odrębną ścieżkę eksportu, ale nie potwierdza to, że exporter śladów wysyła dane do Seq.
- Kod ustawia endpointy osobno dla logów i śladów przez dopisanie `/v1/logs` i `/v1/traces`. Dla bezpośredniego eksportu HTTP/protobuf do Seq bazą powinno być `https://<seq-host>/ingest/otlp` (lub osiągalny adres HTTP w sieci wewnętrznej). Kod parsuje nazwę enuma `HttpProtobuf`; standardowa wartość `http/protobuf` nie pasuje do `Enum.TryParse` i spowoduje fallback do `Grpc`. Seq wymaga TLS dla bezpośredniego gRPC. W konfiguracji eksportera nie ustawiono też nagłówka `X-Seq-ApiKey`; jeśli ingest Seq wymaga klucza, trzeba przekazać go zarówno sinkowi Serilog, jak i exporterowi śladów.
- Ponieważ [appsettings.json](../JobScraper.Web/appsettings.json) zawsze definiuje `OtelEndpoint`, kodowe `configuration["OtelEndpoint"] ?? configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]` wybierze tę wartość przed standardową zmienną `OTEL_EXPORTER_OTLP_ENDPOINT`. Samo ustawienie standardowej zmiennej nie zmieni endpointu eksportera śladów. Użyj klucza `OtelEndpoint` / zmiennej `OTELENDPOINT` albo popraw kolejność/wiązanie konfiguracji.

### Zalecane poprawki i kontrola w Seq

1. Utworzyć jedno współdzielone `ActivitySource` o nazwie identycznej z nazwą przekazaną do `AddSource(...)` (np. stała `JobScraper.Web`) i używać `source.StartActivity(...)` w `ScrapeJobs` oraz `AiSummaryJobs` zamiast `new Activity(...)`. Dodać stabilne, niskocardinality tagi, np. `job.type=scrape` / `job.type=ai_summary`; nie dodawać użytkownika, URL-a oferty ani treści promptu. Logi emitowane w obrębie takiego spana odziedziczą jego kontekst, a spany HTTP/provider będą mogły zostać jego dziećmi.
2. Skierować oba eksportery — logów Serilog i śladów OpenTelemetry — do Seq lub do kolektora, który ma skonfigurowany pipeline `traces` do Seq. Dla bezpośredniego Seq ustaw bazowy endpoint `https://<seq-host>/ingest/otlp`, `OtelProtocol=HttpProtobuf` oraz, jeśli wymagany, nagłówek `X-Seq-ApiKey` w obu eksporterach. Wartość w protokole używanym przez aktualny kod to `HttpProtobuf`, a nie `http/protobuf`.
   Przykład zmiennych rozpoznawanych przez aplikację: `OTELENDPOINT=https://<seq-host>/ingest/otlp` oraz `OTELPROTOCOL=HttpProtobuf`. Host musi być osiągalny z kontenera aplikacji.
3. W Seq sprawdzić osobno obecność logów z `@TraceId` i `@SpanId` oraz spanów z `@TraceId`, `@SpanId`, `@Start` i `@Elapsed` (relacja rodzic–dziecko wykorzystuje `@ParentId`). Jeśli są logi z identyfikatorami, ale nie ma zdarzeń-spanów, działa korelacja logów, lecz brakuje eksportu spanów. Jeśli brak obu, najpierw naprawić adres, protokół, auth header i dostępność endpointu.

Dokumentacja: [Tracing w Seq](https://datalust.co/docs/tracing), [OpenTelemetry .NET SDK — tracing do Seq](https://datalust.co/docs/opentelemetry-net-sdk-traces), [OpenTelemetry .NET SDK — logi do Seq](https://datalust.co/docs/opentelemetry-net-sdk-logs), [przydatne nazwy i atrybuty spanów](https://datalust.co/docs/making-traces-useful).

## Gdzie dodać metryki

Nazwy poniżej są katalogiem możliwości, a nie zakresem pierwszej zmiany. Można je dostosować do konwencji wybranego backendu metryk. `Counter` służy do zliczania zdarzeń, `Histogram` do rozkładu czasów/rozmiarów, a `ObservableGauge` do odczytu aktualnego stanu. Wdrażać je stopniowo, zaczynając od jednego obszaru i najmniejszej liczby plików.

| Obszar i miejsce w kodzie | Proponowane metryki | Przydatne wymiary o niskiej cardinality |
|---|---|---|
| **HTTP aplikacji** — już zbierane w [Modules/Logging/Setup.cs](../JobScraper.Web/Modules/Logging/Setup.cs) | Liczba i czas żądań, statusy HTTP, ruch wychodzący HTTP | metoda HTTP, route template, status code; dla klienta: metoda, host/provider z kontrolowanej listy, wynik |
| **Przebieg scrapowania** — wejście/wyjście `ScrapeJobs`, `ScrapeLists`, `ScrapeDetails` w [ScrapeHandler.cs](../JobScraper.Web/Features/JobOffers/Scrape/ScrapeHandler.cs) | `jobscraper.scrape.runs` (Counter), `jobscraper.scrape.duration` (Histogram), `jobscraper.scrape.semaphore.wait` (Histogram), `jobscraper.scrape.semaphore.timeouts` (Counter) | faza `list/details`, wynik `completed/failed/skipped` dla całego `ScrapeJobs` oraz `success/partial/failure` dla przyszłych pomiarów faz, rodzaj źródła z zamkniętej listy, np. `indeed/jjit/nfj/pracuj/rocket/olx/custom` |
| **Pobieranie list i szczegółów** — [ListScraperBaseHandler.cs](../JobScraper.Web/Features/JobOffers/Scrape/Logic/Common/ListScraperBaseHandler.cs), [DetailsScraperBaseHandler.cs](../JobScraper.Web/Features/JobOffers/Scrape/Logic/Common/DetailsScraperBaseHandler.cs) | `jobscraper.scrape.items` (Counter: znalezione, nowe, zaktualizowane, pominięte), `jobscraper.scrape.item.duration` (Histogram), `jobscraper.scrape.failures` (Counter) | faza, rodzaj źródła, wynik; status błędu jako niewielka kategoria, np. `timeout/browser/network/parse/other` |
| **Zadania TickerQ** — wejścia/wyjścia `ScrapeJobs` i `AiSummaryJobs`, obsługa wyjątków w [JobsExceptionHandler.cs](../JobScraper.Web/Modules/Jobs/JobsExceptionHandler.cs) | `jobscraper.background_job.executions` (Counter), `jobscraper.background_job.duration` (Histogram), `jobscraper.background_job.retries` (Counter), `jobscraper.background_job.schedule_lag` (Histogram: start minus planowany termin) | nazwa zadania z zamkniętej listy (`scrape`, `ai_summary`), wynik, rodzaj uruchomienia (`scheduled/manual`) |
| **Kolejka AI i podsumowania** — [AiSummaryJob.cs](../JobScraper.Web/Features/AiSummary/Logic/AiSummaryJob.cs) oraz handler `SummarizeOfferContent` | `jobscraper.ai.offers.processed` (Counter), `jobscraper.ai.offer.duration` (Histogram), `jobscraper.ai.queue.pending` (ObservableGauge), `jobscraper.ai.queue.oldest_age` (ObservableGauge, po dodaniu trwałego czasu oznaczenia) | wynik `generated/error/skipped`, etap `template/summary/cv_adjustment`, provider/model tylko jeśli jest to ograniczona i stabilna lista |
| **Wywołania dostawcy AI** — granica HTTP w [Integration/AiProvider/AiKernel.cs](../JobScraper.Web/Integration/AiProvider/AiKernel.cs) oraz żądania Mediatora w `Features/AiSummary/Logic` i `Features/Cv/Logic` | `jobscraper.ai.provider.requests` (Counter), `jobscraper.ai.provider.duration` (Histogram), opcjonalnie tokeny i koszt, jeśli provider zwraca wiarygodne usage | kontrolowana nazwa providera, typ operacji (`summary/cv_chat/cv_adjustment/template_selection`), wynik; bez API key i treści promptu |
| **Testowanie custom scraperów** — [CustomScriptTester.cs](../JobScraper.Web/Features/CustomScrapers/Logic/CustomScriptTester.cs) | `jobscraper.custom_scraper.tests` (Counter), `jobscraper.custom_scraper.test.duration` (Histogram), liczba błędów walidacji/wykonania i timeoutów | typ testu, wynik, kategoria błędu; nie używać testowanego URL-a ani dowolnej wartości `DataOrigin` jako wymiaru |
| **SQLite i zapis** — konfiguracja w [Modules/Persistence/Setup.cs](../JobScraper.Web/Modules/Persistence/Setup.cs), operacje w handlerach | czas poleceń DB i `SaveChanges`, błędy poleceń, błędy `SQLITE_BUSY`/lock, wynik migracji przy starcie, czas odpowiedzi prostego testu połączenia | operacja/komponent i kategoria błędu; bez SQL, identyfikatorów rekordów i użytkowników |
| **CV i pliki** — [GenerateCvPdfFromMarkdown.cs](../JobScraper.Web/Features/Cv/PdfGeneration/GenerateCvPdfFromMarkdown.cs), [CvPdfEndpoints.cs](../JobScraper.Web/Features/Cv/CvPdfEndpoints.cs), [CvImageEndpoints.cs](../JobScraper.Web/Features/Cv/CvImageEndpoints.cs) | `jobscraper.cv.pdf.generated` (Counter), `jobscraper.cv.pdf.duration` (Histogram), rozmiar PDF (Histogram), wynik uploadu obrazów | wynik operacji i typ operacji; bez nazw CV, plików, właścicieli i identyfikatorów |
| **Połączenie z przeglądarką** — [PageFactory.cs](../JobScraper.Web/Features/JobOffers/Scrape/Logic/Common/PageFactory.cs) i [ScraperBaseHandler.cs](../JobScraper.Web/Features/JobOffers/Scrape/Logic/Common/ScraperBaseHandler.cs) | czas uruchomienia/połączenia przeglądarki, błędy uruchomienia/połączenia, czas nawigacji, liczba retry | tryb `local/cdp`, typ przeglądarki, kategoria wyniku |
| **Blazor Server** — opcjonalny `CircuitHandler` | aktywne obwody jako gauge, otwarcia/zamknięcia i nieoczekiwane rozłączenia jako counter | wynik/rodzaj zdarzenia; bez użytkownika lub identyfikatora obwodu |

### Ważne szczegóły instrumentacji

- Dla scrapowania raportuj wynik każdej fazy i źródła. `ScrapeHandler` przechwytuje część wyjątków i kontynuuje pracę, a scraper szczegółów ustawia status pojedynczej oferty na `Failed`. Mierz więc również błędy częściowe, nie tylko wyjątki opuszczające funkcję TickerQ.
- Mierz liczbę ofert oznaczonych jako `Marked` w kolejce AI. [UserOffer](../JobScraper.Web/Common/Entities/UserOffer.cs) nie przechowuje osobnego czasu oznaczenia, więc alert o wieku najstarszej pozycji wymaga dodania takiego znacznika lub innego wiarygodnego czasu wejścia do kolejki. Sam licznik podsumowań zakończonych błędem nie pokaże, że zadanie nie uruchomiło się wcale.
- Wymiary muszą mieć skończony zbiór wartości. `DataOrigin` dla custom scraperów, provider AI, metoda i status mogą być użyte tylko po normalizacji/ograniczeniu do znanych kategorii.
- Nie dodawaj do metryk nazw użytkowników, adresów URL ofert, URL-i testów, nazw plików, treści CV/promptów, wyjątków ani identyfikatorów jobów. Takie wartości powodują eksplozję cardinality, a część z nich zawiera dane wrażliwe. Szczegóły pozostaw w kontrolowanych logach i śladach.
- Histogramy czasu powinny mieć jawnie dobrane buckety pasujące do operacji interaktywnych, przeglądarkowych i AI; te operacje mają różne typowe czasy. Agreguj wyniki po wielu przebiegach, zamiast wystawiać czas pojedynczego joba jako etykietę.
- Ustaw jednostki zgodne z instrumentem (`s` dla czasu, `By` dla rozmiarów, brak jednostki dla liczników) i konsekwentnie stosuj je w dashboardach oraz regułach alertów.
- Dla nowych instrumentów utwórz współdzielony `Meter` o stałej nazwie i zarejestruj go w `WithMetrics(...AddMeter(...))` w [Modules/Logging/Setup.cs](../JobScraper.Web/Modules/Logging/Setup.cs). Instrumentację dodawaj bezpośrednio w istniejących metodach, w punktach, w których wynik operacji jest już znany. Nie zmieniaj kolejności ani semantyki logiki biznesowej, obsługi wyjątków, retry, zapisów czy zwracanych wyników; pomiar ma być dodatkowym skutkiem ubocznym.
- Nie dodawaj dekoratorów serwisów ani behaviorów Mediatora. Nie przenoś istniejącej logiki do nowych warstw tylko po to, by ją mierzyć. Rozszerzaj istniejące miejsce wykonania operacji, a rejestrację metryk — istniejącą konfigurację OpenTelemetry.
- Dodaj osobne health checki liveness/readiness. Readiness może sprawdzać bazę i zależności wymagane do pracy; połączenie z AI lub Playwright lepiej raportować oddzielnie/warunkowo, bo ich brak nie musi blokować całego interfejsu.

### Minimalny zakres pierwszego wdrożenia

Pierwszy etap został zrealizowany: dodano licznik `jobscraper.scrape.runs` i histogram `jobscraper.scrape.duration` z wymiarem `result=completed/failed/skipped`. Wynik `failed` oznacza wyjątek opuszczający `ScrapeJobs`, a `skipped` — brak konfiguracji scrapera. `completed` oznacza zakończenie całego handlera bez wyjątku; istniejące wyjątki przechwycone wewnątrz etapów scrapowania nadal mogą oznaczać częściowy problem widoczny w logach, ale nie zmieniają tej etykiety. Dokładniejszy wynik per faza pozostaje kolejnym krokiem, jeśli będzie wymagał dodatkowej instrumentacji. Zmiany kodu ograniczono do trzech plików:

1. w [Modules/Logging/JobScraperMetrics.cs](../JobScraper.Web/Modules/Logging/JobScraperMetrics.cs) utworzono współdzielony `Meter` i instrumenty scrapowania;
2. zarejestrowano ten `Meter` w istniejącym [Modules/Logging/Setup.cs](../JobScraper.Web/Modules/Logging/Setup.cs);
3. dodano pomiary w istniejącym [Features/JobOffers/Scrape/ScrapeHandler.cs](../JobScraper.Web/Features/JobOffers/Scrape/ScrapeHandler.cs), wykorzystując aktualne granice operacji i dostępne już wyniki.

Pierwszy etap nie przebudował scraperów ani przepływu scrapowania, nie zmienił kontraktów handlerów i nie dodał osobnych warstw pośredniczących. W kolejnych etapach nadal pomijać metryki wymagające zmian modelu lub migracji, np. wiek kolejki AI, chyba że uzasadni je osobne zadanie. Instrumentację AI dodać jako następny, mały krok: rozszerzyć współdzielony plik z metrykami i istniejący `AiSummaryJob.cs`. Pozostałe wiersze tabeli są dalszym backlogiem, a nie warunkiem wdrożenia podstawowych metryk.

## Propozycje alertów

Wartości w tabeli są punktami startowymi do kalibracji na podstawie ruchu i harmonogramu wdrożenia. Dla małego wolumenu alerty procentowe powinny wymagać minimalnej liczby zdarzeń, inaczej pojedynczy błąd wygeneruje szum.

| Alert | Warunek początkowy | Priorytet i reakcja |
|---|---|---|
| **JobScraper niedostępny** | Brak health checku lub brak telemetrii przez 3 kolejne interwały monitoringu | Krytyczny: sprawdzić proces/kontener, log startu i połączenie z SQLite. Alarm monitoringu powinien pochodzić z zewnętrznego systemu, nie z samej aplikacji. |
| **Wysoki odsetek błędów HTTP 5xx** | >5% żądań 5xx przez 5 min i co najmniej 20 żądań w oknie | Wysoki: sprawdzić wyjątki aplikacji, SQLite oraz zależności zewnętrzne. |
| **Wolne żądania HTTP** | p95 czasu żądania >1 s przez 10 min dla interfejsu interaktywnego; osobne progi dla uploadu/PDF | Ostrzeżenie: sprawdzić obciążenie DB, wątki, GC i długie operacje wykonywane podczas żądania. Próg dostroić do wymagań UX. |
| **Scraping nie uruchomił się na czas** | Brak udanego przebiegu dłużej niż okres wynikający z Crona plus dopuszczalny czas wykonania | Wysoki: sprawdzić TickerQ, ustawiony harmonogram, scheduler i jego storage. Wyliczać oczekiwany termin z rzeczywistej konfiguracji Cron, nie z jednego stałego progu. |
| **Powtarzające się błędy scrapowania** | Co najmniej 3 nieudane zadania w 15 min albo >20% błędów źródeł przy minimum 10 próbach | Wysoki: sprawdzić Playwright/CDP, dostępność serwisów, zmiany HTML i zapisane statusy ofert. Rozbić alert na ograniczony rodzaj źródła. |
| **Zablokowane scrapowanie** | Co najmniej 2 timeouty `ScrapeSemaphore` w 10 min lub oczekiwanie stale rośnie | Ostrzeżenie: sprawdzić długie joby i konkurujące ręczne/planowane uruchomienia; utrzymujący się problem eskalować. |
| **Kolejka AI zalega** | Po dodaniu czasu oznaczenia: najstarsza oferta `Marked` czeka >15 min; niezależnie liczba oczekujących rośnie przez 3 kolejne okna | Wysoki: sprawdzić uruchomienie TickerQ, konfigurację AI i błędy dostawcy. Próg zależny od oczekiwanego terminu podsumowania. |
| **Dużo błędów podsumowań AI** | >20% błędów w 15 min przy minimum 10 ofertach | Wysoki: sprawdzić dostępność providera, limity API, konfigurację modelu i odpowiedzi o niepoprawnym formacie. |
| **Provider AI wolny lub niedostępny** | Błędy HTTP >10% przy minimum 20 wywołaniach/10 min albo p95 opóźnienia powyżej ustalonego SLO | Ostrzeżenie/wysoki: sprawdzić provider, limity, DNS i łączność. Alert powinien rozróżniać dostawców, jeśli lista jest ograniczona. |
| **Błędy SQLite / blokady** | Dowolny wzrost błędów `SQLITE_BUSY` jest ostrzeżeniem; utrzymujące się błędy zapisu/odczytu przez 5 min — wysoki | Sprawdzić blokujące operacje, czas transakcji, ruch scrapera i stan pliku DB. Readiness fail powinien sygnalizować utratę dostępu do bazy. |
| **Mało miejsca na dysku** | Wolne miejsce <15% jako ostrzeżenie, <5% jako krytyczne, szczególnie na wolumenie `Data` | Monitorować host/wolumen: SQLite, logi, zapisane strony i zrzuty Playwright mogą szybko zapełniać katalog. |
| **Wzrost pamięci lub presja runtime’u** | Pamięć procesu stale >85% limitu kontenera przez 10 min albo rosnąca kolejka ThreadPool/wyraźna presja GC | Ostrzeżenie: sprawdzić długie sesje browsera, circuit Blazora, duże PDF/obrazy i operacje AI. Korzystać też z już zbieranych metryk runtime’u .NET. |
| **Błędy generowania PDF** | >5% błędów w 15 min przy minimum 10 operacjach | Ostrzeżenie: sprawdzić wejściowy Markdown, konfigurację układu i zasoby procesu. |
| **Eksporter/kolektor OTLP nie odbiera telemetrii** | Brak serii w backendzie lub błędy eksportu przez kilka interwałów | Wysoki dla monitoringu: sprawdzić adres i protokół OTLP oraz osiągalność kolektora z kontenera aplikacji. Osobno monitorować sam kolektor. |

## Zalecana kolejność wdrożenia

1. **Zrealizowane — scraping, minimalny pionowy wycinek:** dodano wspólny `Meter`, podłączono go w istniejącym setupie OpenTelemetry i dodano pomiar wyniku oraz czasu w istniejącym `ScrapeHandler`. Zachowano dotychczasowy przebieg logiki; zmiany kodu objęły trzy pliki.
2. **AI:** w osobnym kroku rozszerzyć wspólny plik metryk i dodać pomiary bezpośrednio w istniejącym `AiSummaryJob`; nie wprowadzać behavioru Mediatora ani dekoratorów serwisów.
3. **Podstawowe alertowanie:** wskazać działający kolektor OTLP i skonfigurować alerty na już dostępnych metrykach HTTP/runtime oraz na metrykach scrapowania. Health checki dodać osobno, jeśli są potrzebne dla monitoringu wdrożenia.
4. **Dalszy backlog:** stopniowo rozważyć metryki kolejki AI, TickerQ, SQLite, Playwright/CDP, PDF, storage i obwodów Blazora. Wprowadzać je tylko wtedy, gdy wartość operacyjna uzasadnia dodatkowe zmiany; wymagania dotyczące modelu danych lub migracji traktować jako osobne zadania.
5. **Korelacja:** jeśli potrzebna, dodać spany `ActivitySource` w istniejących operacjach scrapowania i AI; korelować metryki z logami przez trace ID bez przenoszenia danych osobowych do wymiarów metryk.
