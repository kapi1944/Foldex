# Foldex

Lokalna aplikacja Windows/WPF do przeglądania folderów i analizy miejsca na dysku, typów plików oraz duplikatów. Działa bez serwera. Pozwala tworzyć foldery i zmieniać nazwy; celowo nie oferuje **Delete / Move / Replace / Overwrite** dla danych użytkownika.

**Źródłem prawdy jest bieżące repozytorium Foldex.** Stary workspace `C:\Users\Kacper\Documents\Codex\2026-10-01\przeanalizuj-lokalne-dyski-i-foldery-na` pozostaje wyłącznie materiałem referencyjnym do odczytu. Nie budujemy z niego, nie zapisujemy tam zmian i nie usuwamy go.

## Pierwszy skan i powrót do wyników

1. W oknie skanowania zaznacz dyski lub foldery, np. C, D i M. Do wyjątków dodaj `C:\Program Files` i rzeczywistą ścieżkę Dokumentów na C. Każdy wyjątek obejmuje podfoldery wskazanej ścieżki.
2. Wybierz **Skanuj zaznaczone**. Możesz nadać temu zestawowi nazwę i wybrać **Zapisz profil**. Foldex pamięta też ostatni wybór.
3. Następnym razem od razu otworzysz zapisane wyniki. **Zastosuj bez skanu** zmienia zakres prezentacji bez ponownego odczytu zawartości plików. Domyślne odświeżanie jest ręczne. W polu **Odświeżanie przy uruchomieniu** możesz wskazać profil do skanowania w tle.

Foldex domyślnie porównuje pliki ze wszystkimi zapisanymi wynikami z uwzględnieniem wyjątków. Zaznacz **Porównuj tylko zaznaczone lokalizacje**, aby zawęzić grupy do bieżącego wyboru. Pozycje wymagające potwierdzenia nie zwiększają ilości miejsca do odzyskania. Wyniki z odłączonych nośników mają własne oznaczenie i można je ukryć.

**Dane są lokalne.** W katalogu programu znajdują się ustawienia i profile w `wyglad.json`. Indeks `dane\indeks.sqlite` zawiera m.in. ścieżki, informacje o plikach i grupach duplikatów. Foldex ponownie wykorzystuje obliczone skróty z `dane\hashe.sqlite`. Miniatury pozostają w pamięci. Przy aktualizacji zachowaj folder `dane`, `wyglad.json` i `konfiguracja.json`. Jeśli poprzednia wersja trzymała wyniki wyłącznie w pamięci i nie ma zapisanego indeksu, potrzebny jest pierwszy skan.

## Przeglądanie i analiza

- **Explorer:** system plików określa aktualną bezpośrednią zawartość folderu, również pliki spoza indeksu. Filtry i stronicowanie sterują prezentacją. F5 odczytuje tylko bieżący folder, bez rekursywnego skanu i hashowania.
- **Analysis:** SQLite przechowuje wyniki jawnego skanowania: rozmiary rekursywne, oznaczenia analityczne, hashe i duplikaty. Historyczny indeks może być nieaktualny; nie rozstrzyga o istnieniu plików w zwykłym folderze.
- **Wyszukiwanie zaawansowane** (przycisk „Wyszukaj…”, Ctrl+Shift+F): przegląda bieżący stan wybranych dysków/folderów, filtruje po nazwie, ścieżce, rozszerzeniu, rodzaju, rozmiarze, datach, atrybutach i duplikatach (warunki I/LUB), sortuje kliknięciem nagłówka i eksportuje CSV. Tylko odczyt.
- **Raport duplikatów** (przycisk „Raport CSV…” w widokach duplikatów): dla każdej grupy wskazuje `ZOSTAW`, `NADMIAROWA`, `TEN SAM PLIK` lub `SPRAWDŹ`. Zostaje kopia z folderu systemowego lub programu, a w pozostałych przypadkach spoza Pobranych i tymczasowych, bez dopisku kopii, najstarsza, o najkrótszej ścieżce. Pliki zmienione, brakujące lub z odłączonych nośników są do sprawdzenia. To sugestia, nie usuwanie.
- **Panel informacji:** niezależny od Ikon/Szczegółów. Metadane zaznaczonego elementu są pobierane asynchronicznie, z anulowaniem i cache. Panel nie uruchamia pełnych skanów ani hashowania.

Szczegóły modułów i zależności: [ARCHITECTURE.md](ARCHITECTURE.md).

## Wymagania i układ repo

Windows 10/11 x64, .NET Framework 4.8/4.8.1, systemowa biblioteka `winsqlite3.dll`, Windows PowerShell 5.1 lub PowerShell 7. Testy WPF wymagają sesji pulpitu. Kompilacja używa systemowego `csc.exe`; Python nie jest wymagany do builda ani testów.

```text
src/               aplikacja, XAML, konfiguracja wzorcowa, build i testy
launcher/          kod i skrypty osobnego launchera
TEST-LOCAL.ps1     pełny pipeline Debug i Release aplikacji
wyczysc-testy.ps1  sprzątanie zaległych prób testowych (po potwierdzeniu)
TESTY.md           zakres i ograniczenia testów
LAUNCHER.md        działanie i testy lokalnego updatera
DEVELOPMENT.md     zasady dalszej pracy
ARCHITECTURE.md    mapa modułów
CHANGELOG.md       historia obecnego etapu
build/             buildy, pending i izolowane próby (ignorowane)
release/           aplikacja publikowana przez launcher (ignorowana)
logs/              logi launchera (ignorowane)
```

Testy C# pozostają w `src`, ponieważ obecny prosty builder kompiluje je do tego samego EXE. Nie ma osobnego projektu MSBuild ani zależności NuGet.

## Build i uruchamianie

Komendy wykonuj z katalogu nowego repo. Ręczny, samowystarczalny build:

```powershell
.\src\buduj.ps1 -KatalogDocelowy .\build\manual -Tryb Release
.\build\manual\Foldex.exe
```

Builder tworzy katalog docelowy, EXE, konfigurację środowiska uruchomieniowego, `konfiguracja.json` i `kompilacja.json`. Kompilacja nie tworzy katalogu `dane` ani nie kopiuje indeksu czy skrótów. Ścieżka bazy w konfiguracji musi być względna i prowadzić do pliku wewnątrz katalogu aplikacji.

Codzienne uruchamianie z automatycznym lokalnym Release:

```powershell
.\launcher\buduj-launcher.ps1
.\launcher\Foldex-Launcher.exe
```

Launcher publikuje do `release\Foldex.exe`, a stan zapisuje w `release\stan-wydania.json`. Bez zmian źródeł nie buduje ponownie. Przy zmianach buduje w `build\pending`, zachowuje poprzednią wersję i publikuje dopiero po sukcesie. Nie aktualizuje uruchomionego Release. Zachowuje jego dane, cache i konfigurację. Podmiany plików programu przez updater są oddzielne od operacji na danych użytkownika. Więcej: [LAUNCHER.md](LAUNCHER.md).

## Weryfikacja

```powershell
.\TEST-LOCAL.ps1
.\launcher\testuj-launcher.ps1
.\src\smoke-test.ps1
git diff --check
```

Pierwszy skrypt wykonuje Debug build/testy i Release build/testy, w tym WPF, indeks i zrzuty. Drugi sprawdza launcher na kopii źródeł i sztucznych danych. Smoke test buduje świeżą instalację i sprawdza jej uruchomienie. Zaliczone próby są od razu usuwane, nieudane zostają w `build` (3 najnowsze); `-ZachowajArtefakty` zostawia wszystko, a `.\wyczysc-testy.ps1` po potwierdzeniu usuwa zaległe katalogi prób. Zakres oraz rzeczy wymagające oceny ręcznej opisuje [TESTY.md](TESTY.md).

Opublikowane wersje znajdują się na stronie [Releases](https://github.com/kapi1944/Foldex/releases). Po wysłaniu zmian do main proces „Wydanie” przygotowuje paczkę z `Foldex.exe` w zakładce Actions.

Aktualna wersja Assembly i FileVersion: **1.4.0.0** (`src\AssemblyInfo.cs`). Zasady bezpiecznych zmian: [DEVELOPMENT.md](DEVELOPMENT.md).
