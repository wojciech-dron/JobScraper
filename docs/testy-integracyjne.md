# Testy integracyjne — instrukcja dla sesji AI

Ten dokument opisuje istniejącą infrastrukturę `JobScraper.IntegrationTests` i sposób dopisywania testów. Przed zmianami przeczytaj również [AGENTS.md](../AGENTS.md) i [CLAUDE.md](../CLAUDE.md). Źródłem prawdy jest kod: po zmianie infrastruktury sprawdź aktualność poniższych wskazówek.

## Domyślna zasada dla AI

**Przy dodawaniu lub zmianie funkcji aplikacji domyślnie pisz test integracyjny według tego poradnika**: dziedziczenie po `IntegrationTestBase`, rzeczywista baza SQLite, dane przez `ObjectMother`, produkcyjna operacja i asercje na wyniku oraz utrwalonym stanie. Mockuj zewnętrzne granice, nie logikę będącą przedmiotem testu. HTTP stosuj, gdy sprawdzasz kontrakt endpointu; nie jest wymagane dla testu handlera lub projekcji.

Test jednostkowy wybieraj jako wyjątek dla czystej, izolowanej logiki bez bazy i hosta albo na wyraźne polecenie użytkownika. Nie zastępuj domyślnie testu integracji handlera zestawem mocków jego zależności. Nie przepisuj istniejących testów jednostkowych bez potrzeby związanej z zadaniem.

## Kiedy pisać test integracyjny

- Gdy sprawdzasz zapytanie EF Core, projekcję DTO/Facet, relacje, filtry właściciela lub zapis do bazy.
- Gdy sprawdzasz współpracę handlera z rzeczywistą bazą i usługami aplikacji.
- Gdy sprawdzasz endpoint: routing, autoryzację, kod odpowiedzi i zawartość odpowiedzi.
- Dla czystych obliczeń lub logiki bez infrastruktury wybierz `JobScraper.Tests` i test jednostkowy. Ten projekt używa xUnit v2; testy integracyjne używają **xUnit v3**.

Test integracyjny nie musi wykonywać żądania HTTP. W projekcie są zarówno testy zapytań i handlerów, jak i testy endpointów. Nie są to testy interfejsu Blazor ani pełne testy E2E przeglądarki.

## Mapa plików

Ścieżki w tej tabeli są względne do `JobScraper.IntegrationTests/`.

| Plik/katalog | Rola |
| --- | --- |
| `Host/IntegrationTestBase.cs` | Klasa bazowa: scope DI, kontekst bazy, fabryki danych, czas, HTTP i klienci testowi. |
| `Host/BaseTestingFixture.cs` | Wspólny host i reset stanu przed każdym testem; definicja kolekcji xUnit. |
| `Host/WebApiTestFactory.cs` | `WebApplicationFactory<Program>`: konfiguracja hosta, podmiana usług i logowanie. |
| `Host/Persistence/Setup.cs` | SQLite w pamięci, fabryka kontekstu i dekorator `UserJobsContextFactory`. |
| `Host/Persistence/DbRespawner.cs` | Czyszczenie bazy przez Respawn. |
| `Host/Services/ObjectMother.cs`, `Factories/` | Tworzenie encji i zapisywanie danych testowych. |
| `Host/Services/TestAuthHandler.cs` | Testowe uwierzytelnianie i role przekazywane w nagłówkach. |
| `Host/Services/TimeProviderMock.cs` | Kontrolowany czas dla usług korzystających z `ITimeProvider`. |
| `Host/HttpMocks/Setup.cs` | Podmiana handlerów klientów HTTP tworzonych przez fabrykę. |
| `Features/` | Testy ułożone według funkcji aplikacji. |

## Co naprawdę uruchamia infrastruktura

1. `TestingDatabaseFixtureCol` współdzieli `BaseTestingFixture` między klasami dziedziczącymi po `IntegrationTestBase`. Testy tej samej kolekcji nie wykonują się równolegle; nie rozdzielaj ich na niezależne kolekcje współdzielące tę bazę.
2. Fixture uruchamia host aplikacji przez `WebApiTestFactory`. Zadania TickerQ są wyłączone przez `AppSettings:TickerQ:DisableJobs=true`.
3. Baza to **relacyjna SQLite w pamięci**, nie provider `Microsoft.EntityFrameworkCore.InMemory`. Połączenie `Data Source=JobScraperTest;Mode=Memory;Cache=Shared` i otwarte połączenie podtrzymujące utrzymują ją przy życiu.
4. Przed każdym testem `Fixture.TestSetup()` czyści konfigurację wspólnego `MockHttpMessageHandler` i resetuje bazę przez Respawn. Następnie klasa bazowa tworzy scope DI i ustawia `DbContext.CurrentUserName`.
5. Po teście scope jest zwalniany; host jest zwalniany po zakończeniu pracy fixture. Reset bazy odbywa się **przed testem**, nie po każdym teście.

Obecna ścieżka nie wymaga kontenera PostgreSQL ani Dockera. W repozytorium istnieją `PostgresContainer` i zależność Testcontainers, ale fixture ma na stałe niepusty connection string SQLite, a konfiguracja persistence i Respawn również używa SQLite. Nie opisuj tego jako działającego przełącznika na PostgreSQL i nie zakładaj, że ustawienie zmiennej środowiskowej zmieni provider.

## Przepis na nowy test

1. Znajdź odpowiadającą funkcję w `JobScraper.Web/Features/` i najbliższy istniejący test. Sprawdź sygnatury produkcyjne oraz fabryki, zamiast wymyślać API.
2. Dodaj plik pod `JobScraper.IntegrationTests/Features/{Feature}/...`, zachowując istniejący układ katalogów i namespace. Klasa zwykle nazywa się `{TestowanyTyp}Tests`.
3. Dziedzicz po `IntegrationTestBase`, przekazując `BaseTestingFixture` i `ITestOutputHelper` przez primary constructor. Nie twórz drugiego hosta ani własnego resetu bazy dla zwykłego scenariusza.
4. Przygotuj tylko dane i mocki potrzebne scenariuszowi. Używaj `ObjectMother` i metod rozszerzających z `Factories/`.
5. Zapisz dane, opcjonalnie zmień scope, wykonaj rzeczywistą operację i sprawdź wynik oraz istotny stan bazy. Używaj układu Arrange/Act/Assert i opisowej nazwy metody.
6. Dodaj przypadki negatywne i graniczne proporcjonalnie do ryzyka: brak danych, brak opcjonalnej relacji, duplikaty, inny właściciel, brak wymaganej roli, błędna odpowiedź integracji.
7. Uruchom najpierw nową klasę testową, potem właściwy szerszy zakres. Przy naprawie błędu najpierw potwierdź, że test odtwarza błąd przed poprawką.

## Kompletny przykład: projekcja wykonywana przez EF Core

Poniższy wzorzec korzysta z istniejących typów projektu. Przed dodaniem sprawdź, czy scenariusz nie jest już pokryty w `CvListDtoTests`.

```csharp
using JobScraper.IntegrationTests.Factories;
using JobScraper.IntegrationTests.Host;
using JobScraper.Web.Features.Cv.Models;
using Microsoft.EntityFrameworkCore;

namespace JobScraper.IntegrationTests.Features.Cv.Facet;

public class CvProjectionTests(BaseTestingFixture fixture, ITestOutputHelper outputHelper)
    : IntegrationTestBase(fixture, outputHelper)
{
    [Fact]
    public async Task Projection_WithoutImage_ShouldReturnFalse()
    {
        // Arrange
        var cv = ObjectMother.CreateCv(name: "CV bez zdjęcia", hasImage: false);
        await ObjectMother.SaveChangesAsync();
        var cvId = cv.Id;
        ResetServiceScope();

        // Act
        var result = await DbContext.Cvs
            .Where(c => c.Id == cvId)
            .Select(CvListDto.Projection)
            .SingleAsync(CancellationToken);

        // Assert
        result.Name.ShouldBe("CV bez zdjęcia");
        result.HasImage.ShouldBeFalse();
    }
}
```

`Xunit`, `Shouldly`, `ErrorOr` i `Bogus` są dostępne przez `GlobalUsings.cs`. W testach asynchronicznych korzystaj z `CancellationToken` udostępnionego przez klasę bazową (`TestContext.Current.CancellationToken` z xUnit v3).

Projekcję sprawdzaj przez `.Select(...Projection)` **na zapytaniu EF**, przed materializacją. `.Compile()` lub mapowanie listy w pamięci nie sprawdza translacji do SQL. Pokryj też wartości domyślne i brak opcjonalnych relacji, nie tylko wariant ze wszystkimi polami.

## Dane, zapis i scope DI

- Metody `ObjectMother.CreateCv(...)`, `CreateJobOffer(...)`, `CreateUserOffer(...)`, `CreateAiSummaryConfig(...)` itd. dodają encje do kontekstu, ale **nie zapisują ich automatycznie**. Wywołaj `await ObjectMother.SaveChangesAsync()`.
- Fabryki są metodami rozszerzającymi w `Factories/`, nie osobnymi usługami typu `CvObjectMother`. Dodając fabrykę, naśladuj istniejący wzorzec: przyjmij `this ObjectMother`, utwórz encję, wywołaj `objectMother.Add(entity)` i zwróć encję.
- Fabryka CV domyślnie tworzy również obraz; do scenariusza bez obrazu przekaż `hasImage: false`. Sprawdzaj podobne domyślne zależności w pozostałych fabrykach.
- `ResetServiceScope()` zwalnia dotychczasowy scope i tworzy nowy, ale **nie czyści bazy ani mocków HTTP**. Używaj go po zapisie, aby odczyt/ponowna operacja nie korzystały przypadkiem ze starego trackera EF i naprawionych w pamięci relacji.
- Zapisz identyfikatory przed resetem. Po resecie pobierz ponownie serwisy i encje; nie używaj starego `DbContext`, `ObjectMother` ani handlera zależnego od zwolnionego scope.
- Serwis można pobrać z `Scope.ServiceProvider.GetRequiredService<T>()` (namespace `Microsoft.Extensions.DependencyInjection`). Jeśli handler jest tworzony ręcznie, używaj rzeczywistego `DbContext` i zależności ze scope, jak w `CustomListScraperTests`; nie zakładaj, że konkretny handler jest zarejestrowany jako osobny typ w DI.
- Dla operacji zapisu sprawdzaj utrwalony stan w świeżym scope, a nie wyłącznie zwróconą liczbę czy zmodyfikowany obiekt w pamięci.

## Właściciel danych i autoryzacja

Domyślne `CurrentUserName` klasy bazowej to `test@email.com`; taki sam domyślny `owner` ma wiele fabryk. `JobsDbContext` stosuje filtry własności, a testowa konfiguracja zachowuje produkcyjny dekorator `UserJobsContextFactory`.

- Dla innego użytkownika ustaw `CurrentUserName`, a następnie wywołaj `ResetServiceScope()`, aby przenieść tę wartość na nowy `DbContext`. Samo przypisanie właściwości nie aktualizuje istniejącego kontekstu.
- Przygotowując dane, podaj jawnie właściwego `owner`. Zmiana `CurrentUserName` nie zmienia domyślnego argumentu fabryk.
- `GetAuthenticatedClient(email: ..., roles: [...])` tworzy klienta z nagłówkiem autoryzacji `TestScheme`, `X-Test-User` i opcjonalnie `X-Test-Roles`. Domyślny email klienta pochodzi z `CurrentUserName`.
- Tożsamość w żądaniu HTTP i użytkownik kontekstu używanego bezpośrednio w teście to odrębne mechanizmy. `GetAuthenticatedClient(email: "other@email.com")` nie zmienia `DbContext.CurrentUserName` w scope testu.
- `TestAuthHandler` wystawia claims bez prawdziwego logowania, haseł czy JWT. Taki test nie weryfikuje produkcyjnego procesu logowania.
- Dla izolacji danych utwórz rekordy co najmniej dwóch właścicieli i sprawdź, że odczyt/operacja nie udostępnia cudzych danych. Nie obchodź filtra przez `IgnoreQueryFilters()` w testowanej operacji.

Przykład w metodzie klasy dziedziczącej po `IntegrationTestBase` (wymaga `JobScraper.Web.Modules.Auth`):

```csharp
var cv = ObjectMother.CreateCv(owner: CurrentUserName);
await ObjectMother.SaveChangesAsync();
var cvId = cv.Id;
ResetServiceScope();

using var client = GetAuthenticatedClient(roles: [AppRoles.CvManagement]);
using var response = await client.GetAsync($"cv/{cvId}/pdf", CancellationToken);
response.StatusCode.ShouldBe(System.Net.HttpStatusCode.OK);
response.Content.Headers.ContentType!.MediaType.ShouldBe("application/pdf");
```

Dla przypadku bez roli użyj `GetAuthenticatedClient()` i sprawdź `Forbidden`, jak w `CvEndpointTest`. Dla braku uwierzytelnienia jest `GetAnonymousClient()`, ale nie zakładaj automatycznie odpowiedzi `401`: sprawdź schemat endpointu i przekierowania (klient z `CreateClient()` domyślnie podąża za przekierowaniami). Sam `TestAuthHandler` zawsze zwraca sukces, gdy zostanie wywołany, nawet bez `X-Test-User`.

## Zewnętrzny HTTP i czas

`MockHttpMessageHandler` jest singletonem współdzielonym przez klientów tworzonych przez `IHttpClientFactory`. Dostęp do niego daje właściwość o tej samej nazwie w klasie bazowej. Nie wykonuj rzeczywistych wywołań do AI, portali ofert ani innych zewnętrznych usług.

Przykładowy fragment konfiguracji mocka (adres i odpowiedź dopasuj do rzeczywistego kontraktu; wymaga `RichardSzalay.MockHttp`):

```csharp
MockHttpMessageHandler
    .Expect(HttpMethod.Get, "https://example.com/api/jobs")
    .Respond("application/json", "[]");

// Tutaj wykonaj testowaną operację korzystającą z tego klienta HTTP.

MockHttpMessageHandler.VerifyNoOutstandingExpectation();
```

Sprawdzaj metodę, adres i ważne elementy żądania, a nie tylko zwracaj dowolny sukces. Mocki ustawiaj w każdym teście — fixture je czyści. Podmiana dotyczy fabryki klientów HTTP; nie przechwytuje automatycznie `new HttpClient()`, ruchu Playwright ani SDK z własnym transportem. `CustomListScraperTests` omija Playwright przez testową implementację `ScrapeJobs`, ale wykonuje rzeczywistą logikę synchronizacji z bazą. Nie traktuj tego jako testu skryptu ani przeglądarki.

`TimeProvider` w klasie bazowej to scoped `TimeProviderMock`, zarejestrowany również jako `ITimeProvider`. Dla deterministycznych scenariuszy ustaw oba zegary jawnie:

```csharp
TimeProvider.UtcNow = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc);
TimeProvider.UtcOffsetNow = new DateTimeOffset(TimeProvider.UtcNow);
TimeProvider.Advance(TimeSpan.FromHours(1));
```

Po `ResetServiceScope()` powstaje nowy zegar — ustaw go ponownie. Żądanie HTTP ma własny scope, więc ustawienie zegara scope testu nie steruje automatycznie czasem endpointu. Mock nie zastępuje bezpośrednich wywołań `DateTime.UtcNow`. Podobnie generator `ObjectMother.Random` ma stały seed `420`, ale jest statyczny i jego sekwencja nie resetuje się przed każdym testem; nie uzależniaj asercji od kolejności losowań.

## Uruchamianie i diagnostyka

Wykonuj polecenia z katalogu głównego repozytorium. Wymagany jest **SDK .NET 10** (patrz `global.json` i `Directory.Build.props`), nie .NET 9 ze starszej sekcji README. Nie musisz osobno uruchamiać aplikacji przez `dotnet run` — host uruchamia fixture.

```bash
# Jedna klasa
dotnet test JobScraper.IntegrationTests/JobScraper.IntegrationTests.csproj --filter 'FullyQualifiedName~AiSummaryViewModelTests'

# Wszystkie testy integracyjne
dotnet test JobScraper.IntegrationTests/JobScraper.IntegrationTests.csproj

# Całe rozwiązanie (jednostkowe i integracyjne)
dotnet test JobScraper.slnx

# Dokładniejsze wyjście dla wybranej klasy
dotnet test JobScraper.IntegrationTests/JobScraper.IntegrationTests.csproj --filter 'FullyQualifiedName~CvListDtoTests' --logger 'console;verbosity=detailed'
```

Host przekazuje logi do wyjścia testu przez `TestLoggerProvider`; standardowy poziom to `Error`, a dla EF Core `Information`, co ułatwia analizę SQL. W konfiguracji testowej włączono szczegółowe błędy i logowanie wrażliwych danych EF — nie używaj prawdziwych danych ani sekretów.

Gdy test zawodzi, sprawdź kolejno: zapis danych, `owner` i bieżącego użytkownika, wymagane role, scope i tracking EF, dopasowanie mocka HTTP, a następnie translację zapytania. Nie wyłączaj testu ani nie osłabiaj asercji, aby uzyskać zielony wynik. SQLite nie potwierdza zgodności z PostgreSQL. Ponadto konfiguracja testowa ignoruje `PendingModelChangesWarning`, więc zielony test nie dowodzi kompletności migracji.

## Wzorce do przeczytania i lista kontrolna AI

- [AiSummaryViewModelTests](../JobScraper.IntegrationTests/Features/AiSummary/Facet/AiSummaryViewModelTests.cs): projekcja konfiguracji z relacją do CV.
- [CvListDtoTests](../JobScraper.IntegrationTests/Features/Cv/Facet/CvListDtoTests.cs): projekcja relacji oraz brak opcjonalnych danych.
- [CvEndpointTest](../JobScraper.IntegrationTests/Features/Cv/Pdf/CvEndpointTest.cs): endpoint PDF i brak wymaganej roli. Istniejący test zapisuje `output.pdf` w drzewie źródeł; w nowych testach preferuj asercje na odpowiedzi w pamięci zamiast kopiować ten efekt uboczny.
- [CustomListScraperTests](../JobScraper.IntegrationTests/Features/JobOffers/Scrape/Common/CustomListScraperTests.cs): integracja handlera z bazą, deduplikacja, firmy i słowa kluczowe, bez uruchamiania przeglądarki.

Przed zakończeniem zadania sprawdź:

- [ ] Test używa istniejącej klasy bazowej, fabryk i właściwego katalogu funkcji.
- [ ] Dane są zapisane, właściciel i role są jawne tam, gdzie wpływają na wynik.
- [ ] Test wykonuje produkcyjne zapytanie/operację; nie mockuje elementu, którego zachowanie ma potwierdzić.
- [ ] Asercje obejmują istotny wynik i skutki uboczne oraz potrzebne przypadki negatywne.
- [ ] Nie wymaga sieci, sekretów, kolejności testów ani pozostałości danych; nie tworzy zbędnych plików wynikowych.
- [ ] Uruchomiono odpowiedni zakres testów i podano rzeczywisty wynik. Jeśli uruchomienie było niemożliwe, raport jasno wskazuje przyczynę — bez deklarowania sukcesu.