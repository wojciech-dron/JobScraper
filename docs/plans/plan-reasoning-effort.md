# Plan: `ProviderConfig.ReasoningEffort`

Dodać opcjonalne ustawienie poziomu rozumowania w `ProviderConfig`. Pierwsza wersja obsługuje wyłącznie endpoint OpenRouter, również dla modeli Claude dostępnych przez tę bramkę. Brak ustawienia zachowuje domyślne zachowanie modelu; jawne `none` oznacza żądanie wyłączenia rozumowania.

## Kroki

1. **Konfiguracja.** W `JobScraper.Web/Integration/AiProvider/AiProvidersConfig.cs` dodać `string? ReasoningEffort`. Przy wiązaniu `Integration:AiProviders` dopuścić `max`, `xhigh`, `high`, `medium`, `low`, `minimal` i `none`. Błąd walidacji powinien wskazywać nazwę wpisu providera i dozwolone wartości.
2. **Integracja.** W `JobScraper.Web/Integration/AiProvider/AiKernel.cs` obsłużyć ustawienie centralnie dla wszystkich funkcji korzystających z kernela. W żądaniu Chat Completions do OpenRouter wysłać np. `"reasoning": { "effort": "high" }`. Sprawdzić, czy obecny konektor Semantic Kernel pozwala przekazać dodatkowe pole w takim kształcie. Jeśli nie, użyć dedykowanego `DelegatingHandler` na nazwanym kliencie OpenRouter. Dla `null` pominąć cały obiekt `reasoning`. Ustawienie opcji dla innego endpointu powinno skutkować błędem walidacji konfiguracji.
3. **Zgodność i dokumentacja.** Lokalnie walidować wartości API, a zgodność poziomu z konkretnym modelem pozostawić OpenRouter. Model z obowiązkowym rozumowaniem odrzuci `none`. Ewentualny przyszły selektor w UI oprzeć na `reasoning.supported_efforts` i `reasoning.mandatory` z `GET /api/v1/models`. W README pokazać przykład `Integration__AiProviders__Main__ReasoningEffort=low` i wyjaśnić, że tokeny rozumowania mogą zużyć budżet dostępny również dla widocznej odpowiedzi.
4. **Weryfikacja.** W teście przechwytującym HTTP bez rzeczywistego połączenia z OpenRouter sprawdzić, że `high` i `none` trafiają do `reasoning.effort`, brak ustawienia pomija `reasoning`, a niedozwolona wartość lub ustawienie opcji dla innego endpointu daje czytelny błąd konfiguracji.

## Rozszerzenie o innych dostawców

- Zachować `ReasoningEffort` jako wspólną opcję konfiguracji. Walidację dozwolonych poziomów i mapowanie na JSON umieścić w warstwie integracji właściwej dla dostawcy i rodzaju API. W pierwszej wersji wystarczy wydzielone mapowanie OpenRouter; wspólny interfejs dla adapterów można wprowadzić przy dodawaniu drugiego dostawcy.
- **OpenAI bezpośrednio:** Chat Completions przyjmuje pole `reasoning_effort`, a Responses API używa `reasoning.effort`. Dodać mapowanie dla faktycznie używanego API oraz osobną walidację poziomów.
- **Anthropic bezpośrednio:** natywne Messages API używa `output_config.effort` w obsługiwanych modelach. Wymaga osobnego konektora oraz uwzględnienia ustawień `thinking`; nie mapować `none` automatycznie na `output_config.effort`.
- Przy dodawaniu dostawcy rozszerzyć testy przechwytujące HTTP o właściwy format żądania, pominięcie pola przy braku ustawienia i odrzucenie nieobsługiwanych wartości. Nie zakładać obsługi parametru wyłącznie na podstawie zgodności endpointu z API OpenAI.

## Źródła

- [OpenRouter — Reasoning Tokens](https://openrouter.ai/docs/guides/best-practices/reasoning-tokens)
- [OpenRouter — Models API](https://openrouter.ai/docs/api/api-reference/models/list-all-models-and-their-properties)
