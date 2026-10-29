# Plan: prosta historia skryptów custom scraperów

## Cel i zakres

Dodać historię zapisanych zestawów skryptów dla każdej konfiguracji `CustomScraperConfig` oraz możliwość ich porównania i przywrócenia w UI. Historia ma obejmować zmiany ręczne i zaakceptowane propozycje agenta z [planu naprawy scraperów](scraper-repair-plan.md).

Wpis historii jest migawką całego zestawu: skryptu listy, szczegółów i paginacji oraz flagi `DetailsScrapingEnabled`. Aktywne skrypty nadal znajdują się w `CustomScraperConfig` i są odczytywane przez istniejące scrapery.

## Stan obecny

- `CustomScraperEditPage.SaveAsync()` zapisuje konfigurację bezpośrednio przez EF Core. `UpdatableInterceptor` ustawia `UpdatedAt`, ale nie przechowuje historii.
- `CustomScraperConfig` jest współdzielony i nie implementuje `IOwnable`.
- Skrypty początkowe pochodzą z zasobów osadzonych i danych seedowanych przez migracje.
- Trwający scraping może korzystać z wcześniej odczytanej konfiguracji; handler szczegółów buforuje konfigurację.

## Etapy implementacji

### 1. Model historii i migracja

1. Dodać encję `CustomScraperScriptHistory` z identyfikatorem, `CustomScraperConfigId`, czasem utworzenia w UTC oraz kopiami `ListScraperScript`, `DetailsScraperScript`, `PaginationScript` i `DetailsScrapingEnabled`.
2. Zachować wartości `null` i puste ciągi; ograniczenia długości skryptów ustalić spójnie z aktywną konfiguracją. Dodać indeks umożliwiający pobieranie historii danej konfiguracji od najnowszej oraz klucz obcy z kaskadowym usuwaniem historii przy usunięciu konfiguracji.
3. Zarejestrować encję w `JobsDbContext` i utworzyć migrację dodającą tabelę. **Nie tworzyć wpisów początkowych w migracji** — historia istniejących konfiguracji pozostanie pusta do pierwszej zmiany.
4. Przygotować migrację przez `pwsh ./add-migration.ps1 <Name>` uruchomione z katalogu `scripts/`. Sprawdzić jej zastosowanie na istniejącej i pustej bazie SQLite.

### 2. Tworzenie historii przez interceptor EF

1. Dodać interceptor `SaveChanges`, zarejestrowany dla kontekstu używanego przez aplikację, analogicznie do `UpdatableInterceptor`. Obsłużyć zarówno synchroniczne, jak i asynchroniczne zapisy.
2. Dla nowej konfiguracji utworzyć jeden wpis z jej stanem początkowym.
3. Dla istniejącej konfiguracji tworzyć wpis tylko wtedy, gdy zmieni się przynajmniej jeden z trzech skryptów lub `DetailsScrapingEnabled`. Sama zmiana np. `Domain` albo URL-a testowego nie tworzy wpisu.
4. Przy pierwszej zmianie konfiguracji bez historii zapisać dwie migawki: **poprzedni stan** z oryginalnych wartości EF oraz **nowy stan**. Dzięki temu można wrócić do skryptu sprzed wprowadzenia historii. Przy kolejnych zmianach zapisywać tylko nowy stan.
5. Dodać wpisy do tego samego kontekstu i zapisać je atomowo z konfiguracją w ramach tego samego `SaveChanges`. Obsłużyć niepowodzenia i ponowienia tak, aby nie pozostawały zduplikowane wpisy w kontekście ani częściowy zapis w bazie.
6. Zapewnić wiarygodne oryginalne wartości: aktualizacje powinny działać na encji odczytanej i śledzonej przez EF. Przeanalizować i przetestować przypadek odłączonej encji; jeśli poprzednie wartości nie są dostępne, nie zapisywać błędnej migawki — przed zapisem pobrać stan z bazy albo jawnie odrzucić taką ścieżkę.
7. Sprawdzić współdziałanie z istniejącym `UpdatableInterceptor`, zapisami nowych konfiguracji z generowanym ID oraz zachowanie przy kilku zmienionych konfiguracjach w jednym `SaveChanges`.

Interceptor obejmuje operacje przechodzące przez zarejestrowany `DbContext` i `SaveChanges`. Bezpośredni SQL, migracje i operacje pomijające Change Tracker nie tworzą historii automatycznie; przyszłe zmiany seedowanych skryptów w migracjach trzeba rozpatrywać osobno.

### 3. Historia i przywracanie w UI

1. Dodać do edytora widok historii dla zapisanej konfiguracji: czas utworzenia oraz podgląd i porównanie skryptów oraz flagi szczegółów z aktywnym zestawem. Historię istniejącej konfiguracji bez zmian wyświetlić jako pustą.
2. Dodać akcję przywracania wskazanej migawki. Sprawdzić, czy wpis należy do danej konfiguracji, i pokazać użytkownikowi zakres zmian przed potwierdzeniem.
3. Przywrócić wszystkie trzy skrypty i flagę szczegółów do śledzonej konfiguracji, a następnie zapisać je przez `SaveChanges`. Interceptor utworzy nowy wpis z przywróconym stanem; starsze wpisy pozostaną niezmienione. Przywrócenie identycznego stanu nie tworzy duplikatu.
4. Przed przywróceniem zapewnić świadomą decyzję dotyczącą niezapisanych zmian w edytorze. Pozostałe pola, np. `DataOrigin`, `Domain` i URL-e testowe, nie są częścią migawki i nie są przywracane.
5. W potwierdzeniu usuwania konfiguracji poinformować, że jej historia zostanie usunięta. W komponentach korzystać z `IDbContextFactory<JobsDbContext>`.

### 4. Integracja z agentem

- Samo wygenerowanie, testowanie lub odrzucenie propozycji nie tworzy wpisu historii.
- Zaakceptowana propozycja trafia do edytora. Dopiero zapis konfiguracji uruchamia interceptor i zapisuje migawkę, jeśli zestaw faktycznie się zmienił.
- W MVP historia nie oznacza autora ani źródła zmiany; nie rozróżnia edycji ręcznej, przywrócenia i pomocy AI.

### 5. Testy i weryfikacja

- **Migracja:** brak wpisów początkowych dla istniejącej bazy; poprawne uruchomienie na nowej bazie z seedami.
- **Interceptor:** nowa konfiguracja; pierwsza zmiana istniejącej konfiguracji bez historii; kolejne zmiany; brak zmian skryptów; zmiana samej flagi; zachowanie `null` i pustych ciągów.
- **Poprzedni stan:** poprawność wartości przy śledzonej encji, bezpieczne zachowanie dla odłączonej encji, kilka konfiguracji w jednym zapisie.
- **Atomowość:** awaria zapisu i ponowienie nie pozostawiają częściowych danych ani duplikatów; poprawne powiązanie wpisu z nową konfiguracją.
- **Przywracanie i UI:** właściwa konfiguracja, pełna migawka, nowy wpis po zmianie, brak wpisu dla identycznego stanu, niezapisane zmiany i kaskadowe usunięcie historii.
- **Agent:** wpis powstaje dopiero po zaakceptowaniu i zapisaniu zmienionej propozycji.
- Uruchomić `dotnet build JobScraper.slnx` i `dotnet test JobScraper.slnx`; ręcznie sprawdzić historię, porównanie i przywrócenie w UI.

## Kryteria ukończenia

- Zapisana zmiana skryptu lub flagi tworzy migawkę atomowo ze zmianą konfiguracji.
- Pierwsza zmiana istniejącej konfiguracji pozwala wrócić do jej poprzedniego stanu, mimo braku wpisu w migracji.
- Użytkownik może przejrzeć historię i przywrócić wcześniejszy zestaw; przywrócenie jest zapisywane jako kolejny wpis.
- Zmiany pól poza zakresem migawki oraz niezapisane propozycje nie tworzą historii.

## Możliwe rozszerzenia

- Token współbieżności i obsługa konfliktów równoczesnej edycji: interceptor sam nie zapobiega nadpisaniu zmian innego użytkownika.
- Zapisywanie autora, źródła zmiany i powiązania przywrócenia z pierwotnym wpisem.
- Polityka retencji historii i stronicowanie dla dużej liczby wpisów.
