# Lokalny launcher aplikacji Foldex

Z katalogu repo jednorazowo zbuduj launcher:

```powershell
.\launcher\buduj-launcher.ps1
```

Na co dzień uruchamiaj `launcher\Foldex-Launcher.exe`. Możesz utworzyć skrót do tego pliku. Wymagany jest Windows x64 z .NET Framework 4.8/4.8.1 i systemowym Windows PowerShell. Ścieżki wynikają z położenia launchera; repo można przenieść.

Launcher porównuje skróty SHA-256 nazw i zawartości plików `src\*.cs`, `*.xaml`, `*.manifest`, `*.config`, `*.ico`, `buduj.ps1` i `konfiguracja.json`. Jeśli źródła się nie zmieniły, a skróty EXE i jego konfiguracji są poprawne, od razu uruchamia aplikację. Przy zmianie buduje Release z migawki źródeł w `build\pending\<id>`, pokazując małe okno postępu. Wykonuje krótką kontrolę `--test` na pustej bazie w katalogu próby. Pełny zestaw testów aplikacji uruchamia się osobno przez `TEST-LOCAL.ps1`.

Po sukcesie katalog aplikacji wygląda tak:

```text
launcher/
  Foldex-Launcher.exe
  Foldex-Launcher.exe.config
  ustawienia.json              # po zapisaniu ustawienia
release/
  Foldex.exe
  Foldex.exe.config
  konfiguracja.json
  kompilacja.json
  stan-wydania.json            # wersja i skróty źródeł, EXE oraz konfiguracji EXE
  wyglad.json                  # ustawienia i profile użytkownika
  dane/indeks.sqlite           # po skanie
  dane/hashe.sqlite            # pamięć skrótów
  poprzednie/<data-id>/        # kopia poprzednich plików programu
logs/launcher-<data-id>.log
```

Podmiana jest transakcyjna na poziomie plików: najpierw kopia poprzednich plików programu i dziennik, następnie atomowe podmiany pojedynczych plików, EXE jako ostatni. Po przerwaniu publikacji kolejny start odtwarza poprzednie wydanie z dziennika. Launcher nie przenosi katalogu danych, nie kopiuje indeksu ani miniaturek i zachowuje istniejącą konfigurację oraz ustawienia aplikacji. Krótka kontrola tworzy wyłącznie sztuczną bazę w `build\pending`; ta baza nie trafia do Release. Uruchomiony Release blokuje budowanie i publikację. Równoległe launchery są chronione blokadą pliku.

**Przejście na Foldex.** Uruchom nowy plik `Foldex-Launcher.exe` zamiast starego skrótu. Launcher rozpoznaje również proces i dziennik poprzedniego wydania. Przed migracją sprawdza stan starej instalacji. Pliki programu z potwierdzonego wydania zachowuje w `release\poprzednie`. Brak pliku kopii potrzebnego przy odzyskiwaniu zatrzymuje operację przed pierwszą zmianą. Zapisanych profili i danych nie trzeba przenosić ręcznie.

Przy błędzie dostępne są „Uruchom ostatnią działającą”, „Pokaż log” i „Zamknij”. Bez wcześniejszego poprawnego Release pierwszy przycisk jest nieaktywny. Ustawienie „Automatycznie buduj po zmianach źródeł” jest domyślnie włączone; zapisywane jest w `launcher\ustawienia.json`. Aby zmienić je bez oczekiwania na zmianę źródeł:

```powershell
.\launcher\Foldex-Launcher.exe --ustawienia
```

Przy wyłączonej opcji launcher uruchamia ostatni poprawny Release. Jeśli go nie ma, informuje o błędzie. Po zmianie kodu samego launchera ponów `buduj-launcher.ps1`; launcher aktualizuje aplikację, a własny EXE budowany jest oddzielnie.

Osiem scenariuszy obejmuje brak zmian, poprawną aktualizację, migrację do Foldex, błąd kompilacji, ustawienia, ochronę uruchomionej aplikacji, odzyskiwanie transakcji i okno błędu ze zrzutem PNG.

```powershell
.\launcher\testuj-launcher.ps1
```

Testy korzystają wyłącznie z kopii repo i sztucznych danych w ignorowanym katalogu `build\testy-launchera`. Parametr `-ZachowajArtefakty` zachowuje raport JSON, zrzut i log. Do przygotowania Release bez otwierania aplikacji służy `Foldex-Launcher.exe --przygotuj`. Polecenie respektuje ustawienie automatycznego budowania.
