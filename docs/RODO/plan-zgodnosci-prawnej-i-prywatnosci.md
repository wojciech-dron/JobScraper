# Minimalny plan: dostęp do CV i informacja o prywatności

**Zakres:** publiczna strona JobScraper, bez celu zarobkowego. Plan obejmuje tylko dwa uzgodnione działania: ograniczenie funkcji CV rolą oraz przedstawienie informacji o prywatności przed rejestracją.

Ręczna procedura obsługi żądania usunięcia danych znajduje się w osobnym dokumencie: [plan-recznego-usuwania-danych.md](plan-recznego-usuwania-danych.md).

Brak celu zarobkowego nie wyłącza automatycznie RODO. Publiczne udostępnianie kont innym osobom zwykle wykracza poza wyjątek czysto osobisty/domowy. Ten plan nie jest opinią prawną ani potwierdzeniem pełnej zgodności usługi.

## 1. Schować CV Management za uprawnieniem

### Wdrożenie

- Dodać rolę przeznaczoną dla użytkowników dopuszczonych do CV, np. `CvManagement` w `Modules/Auth/AppRoles.cs`.
- Domyślnie nie przydzielać tej roli nowym kontom. Nadawać ją ręcznie zaufanym użytkownikom; zdecydować, czy dostęp ma również mieć rola `Admin`.
- Ukryć pozycję **CV management** w `Blazor/Layout/NavMenu.razor` dla pozostałych ról.
- Zmienić autoryzację stron w `Features/Cv/_Imports.razor` z samego `[Authorize]` (dowolne zalogowane konto) na wymaganą rolę.
- Dodać tę samą kontrolę roli do endpointów obrazów i PDF w `Features/Cv/CvImageEndpoints.cs` oraz `Features/Cv/CvPdfEndpoints.cs`. Obecne `.RequireAuthorization()` wymaga tylko zalogowania, więc samo schowanie linku nie wystarczy.
- Sprawdzić inne strony lub endpointy, które odczytują CV albo przekazują CV do AI. Jeżeli mają być niedostępne dla zwykłego konta, muszą stosować tę samą kontrolę.

### Kryteria akceptacji

- Zwykłe nowe konto nie widzi linku i nie może otworzyć stron CV bezpośrednim adresem.
- Zwykłe konto nie może pobrać PDF/obrazu ani wywołać innego endpointu CV bez uprawnienia.
- Użytkownik z dopuszczoną rolą nadal korzysta z funkcji CV.
- Rola nie jest nadawana podczas zwykłej rejestracji.

## 2. Dodać informację o prywatności przed rejestracją

### Wdrożenie

- Dodać krótką informację nad formularzem w `Features/Account/Pages/Register.razor` oraz link do pełnej, łatwo dostępnej strony, np. `Features/Legal/Privacy.razor`.
- Wskazać administratora i kontakt, cele oraz podstawy przetwarzania, kategorie danych, odbiorców, okresy lub kryteria retencji, prawa użytkowników i możliwość skargi do Prezesa UODO.
- Dla kont z dostępem do scrapowania opisać co najmniej e-mail konta, adresy/źródła i filtry używane do scrapowania, zapisane przypisania ofert oraz dane techniczne/logi — zgodnie z tym, co faktycznie zapisuje wdrożenie.
- Jeśli uprawnieni użytkownicy mogą używać CV/AI, opisać to także w pełnej informacji: przechowywanie treści CV i przekazywanie jej do faktycznego dostawcy AI. Podać odbiorcę i ewentualny transfer poza EOG zgodnie z konfiguracją publicznej instancji.
- Opisać prawdziwe zasady przechowywania i usuwania. W przejrzanym kodzie `DeletePersonalData.razor` usuwa konto Identity, ale nie widać w tym miejscu usuwania osobnych rekordów aplikacji przypisanych przez `Owner`; przed publikacją sprawdzić działanie wdrożonej wersji i nie obiecywać pełnego usunięcia, jeśli nie jest realizowane.
- Nie dodawać ogólnego obowiązkowego checkboxa „zgadzam się na RODO”. Informacja o prywatności ma informować; zgoda jest potrzebna tylko dla tych celów, dla których rzeczywiście stanowi podstawę prawną.

### Kryteria akceptacji

- Użytkownik widzi link do informacji przed wysłaniem formularza rejestracji.
- Tekst zgadza się z faktyczną konfiguracją danych, retencji i dostawców.
- Opis CV/AI nie sugeruje, że dane trafiają do jednego dostawcy, jeśli konfiguracja pozwala wybrać innego.
- Komunikat o usuwaniu konta odpowiada temu, co usuwa aplikacja.

## Granice tego planu

To jest ograniczony zakres zgodny z prośbą, a nie kompletna lista obowiązków RODO. Niezależnie od tych dwóch zmian administrator publicznej instancji nadal odpowiada za zgodną podstawę przetwarzania, bezpieczeństwo, dostawców, retencję i realizację praw użytkowników. Jeżeli scraper zapisuje dane identyfikujące osoby z ogłoszeń, trzeba osobno ocenić obowiązek z art. 14 RODO. Nie dodawać banera cookies ani zgody marketingowej, jeśli odpowiednio nie ma niekoniecznych cookies lub marketingu.

## Źródła

- [RODO — rozporządzenie (UE) 2016/679, EUR-Lex](https://eur-lex.europa.eu/eli/reg/2016/679/oj?locale=pl), w szczególności art. 5–6, 9, 12–15, 17, 24–25, 28, 30 i 32.
- [Prawo komunikacji elektronicznej, ELI](https://eli.gov.pl/api/acts/DU/2024/1221/text.html), art. 398–399 — tylko jeśli strona wysyła marketing lub używa niekoniecznych identyfikatorów w urządzeniu użytkownika.
