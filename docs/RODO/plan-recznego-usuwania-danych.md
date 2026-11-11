# Ręczna procedura usuwania danych użytkownika

Stosuj tę checklistę, gdy użytkownik napisze z prośbą o usunięcie danych **albo skorzysta z opcji „Delete data and close my account”**. Usunięcie konta uruchamia checklistę — nie zakładaj, że aplikacja skasowała wszystkie powiązane dane.

## Kroki

1. **Zarejestruj i zweryfikuj wniosek.** Zapisz datę, adres konta i zakres żądania. Potwierdź, że prośba pochodzi od tej osoby, używając zalogowanej sesji lub znanego adresu konta; nie żądaj kopii dokumentu tożsamości, jeśli nie jest to konieczne. Odpowiedz co do zasady w ciągu miesiąca.
2. **Odszukaj dane według konta.** Sprawdź rekord w Identity (`AspNetUsers`) oraz wszystkie rekordy przypisane przez `Owner` równy adresowi e-mail: zapisane oferty/przypisania użytkownika, aplikacje, CV, obrazy, konfiguracje scrapowania i AI. Sprawdź też inne encje i pola tekstowe, w których adres mógł zostać zapisany.
3. **Usuń dane użytkownika, nie cudze ani wspólne dane bez potrzeby.** Skasuj rekordy i pliki należące do tego konta oraz adres e-mail z pól i treści, jeśli nie istnieje odrębna podstawa ich dalszego przechowywania. Przy współdzielonych `JobOffer` usuń przypisanie użytkownika; nie kasuj ogłoszenia współdzielonego, jeśli nie zawiera danych tej osoby i nadal jest potrzebne innym użytkownikom. Jeżeli część danych musi zostać zachowana z konkretnego obowiązku prawnego, ogranicz ją i odnotuj podstawę oraz termin usunięcia.
4. **Usuń logi w Seq ręcznie.** Wyszukaj dokładny adres e-mail (również wariant znormalizowany) oraz powiązane wartości, np. `UserName`/`UserLogin`. Zweryfikuj zdarzenia i usuń pasujące wpisy, jeśli używana wersja Seq udostępnia taką operację. Jeśli nie da się ich selektywnie usunąć, nie kasuj wspólnych logów innych użytkowników; uzgodnij bezpieczną metodę z administratorem Seq i zanotuj realny termin usunięcia/wygaśnięcia. Sprawdź także inne używane logi (np. `Data/logs`) i kopie.
5. **Uwzględnij dostawców i kopie.** Jeśli dane tej osoby trafiły do hostingu, Seq lub dostawcy AI działającego jako procesor, wyślij żądanie usunięcia zgodnie z umową/procedurą dostawcy. Zapisz okres wygaśnięcia kopii zapasowych i nie przywracaj usuniętych danych bez ponownego zastosowania usunięcia.
6. **Zamknij sprawę.** Sprawdź ponownie bazę, pliki i Seq; odpowiedz użytkownikowi, co usunięto i czy coś pozostaje wraz z podstawą/terminem. Zachowaj jedynie minimalny zapis obsługi wniosku potrzebny do wykazania realizacji, bez niepotrzebnej kopii usuniętych danych.

## Uwaga o aktualnej implementacji

W repozytorium `DeletePersonalData.razor` usuwa konto Identity, natomiast rekordy aplikacji mają osobne pole `Owner`; potraktuj ręczne usuwanie jako konieczne, dopóki wdrożenie automatycznego kasowania nie obejmie wszystkich tych miejsc. Nie obiecuj użytkownikowi natychmiastowego skasowania każdej kopii, jeśli działa określony cykl retencji backupów — podaj prawdziwy termin.
