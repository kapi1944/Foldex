param([switch]$ZachowajArtefakty)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'sprzatanie-testow.ps1')
$zegarProby=[Diagnostics.Stopwatch]::StartNew()
$katalogRepo=Split-Path -Parent $PSScriptRoot
$katalogProby=Join-Path $katalogRepo ('build\testy\smoke-'+[Guid]::NewGuid().ToString('N'))
$katalogAplikacji=Join-Path $katalogProby 'aplikacja'
$exe=Join-Path $katalogAplikacji 'Foldex.exe'
$plikiProgramu=@('Foldex.exe','Foldex.exe.config','konfiguracja.json','kompilacja.json')
$proces=$null
function Sprawdz-Uruchomienie {
    $proces=Start-Process -FilePath $exe -WorkingDirectory $katalogRepo -WindowStyle Hidden -PassThru
    try{
        $zegar=[Diagnostics.Stopwatch]::StartNew()
        do{
            Start-Sleep -Milliseconds 200
            $proces.Refresh()
            if($proces.HasExited){throw ('Aplikacja zakończyła się przed otwarciem okna: '+$proces.ExitCode)}
        }while($proces.MainWindowHandle -eq 0 -and $zegar.ElapsedMilliseconds -lt 15000)
        if($proces.MainWindowHandle -eq 0){throw 'Nie powstało główne okno aplikacji.'}
        Start-Sleep -Seconds 3
        $proces.Refresh()
        if($proces.HasExited){throw 'Aplikacja zakończyła się zaraz po starcie.'}
        foreach($nazwa in @('blad-uruchomienia.log','blad-krytyczny.log','bledy.log')){
            if(Test-Path -LiteralPath (Join-Path $katalogAplikacji $nazwa)){throw ('Błąd aplikacji: '+$nazwa)}
        }
    }finally{
        if(-not $proces.HasExited){$null=$proces.CloseMainWindow();if(-not $proces.WaitForExit(5000)){$proces.Kill();throw 'Aplikacja nie zamknęła się poprawnie.'}}
        $proces.Dispose()
    }
}
function Uruchom-Kontrole([string[]]$Argumenty){
    $proces=Start-Process -FilePath $exe -ArgumentList $Argumenty -WorkingDirectory $katalogRepo -WindowStyle Hidden -PassThru
    try{
        if(-not $proces.WaitForExit(30000)){$proces.Kill();throw 'Przekroczono czas kontroli indeksu/skanu.'}
        if($proces.ExitCode -ne 0){throw ('Kontrola zakończyła się kodem '+$proces.ExitCode)}
    }finally{$proces.Dispose()}
}
function Sprawdz-Odmowe([string[]]$Argumenty,[string]$Baza){
    $przed=(Get-FileHash -LiteralPath $Baza).Hash
    $proces=Start-Process -FilePath $exe -ArgumentList $Argumenty -WindowStyle Hidden -PassThru -Wait
    try{
        if($proces.ExitCode -ne 1 -or (Get-FileHash -LiteralPath $Baza).Hash -ne $przed){throw 'Nie zachowano bazy przy błędzie odczytu lub zapisu.'}
    }finally{$proces.Dispose()}
}
function Sprawdz-Trwalosc {
    # Oddzielna instalacja pozwala sprawdzić pierwszy skan bez zakładania bazy przez --test.
    $katalogAplikacji=Join-Path $katalogProby 'trwalosc'
    $exe=Join-Path $katalogAplikacji 'Foldex.exe'
    New-Item -ItemType Directory -Path $katalogAplikacji | Out-Null
    foreach($plik in $plikiProgramu){Copy-Item -LiteralPath (Join-Path $katalogProby "aplikacja\$plik") -Destination $katalogAplikacji}
    $zrodlo=Join-Path $katalogProby 'dane-trwalosci'
    New-Item -ItemType Directory -Path (Join-Path $zrodlo 'kopie') -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $zrodlo 'oryginal.txt'),'Dwie identyczne kopie')
    Copy-Item -LiteralPath (Join-Path $zrodlo 'oryginal.txt') -Destination (Join-Path $zrodlo 'kopie\drugi.txt')
    [IO.File]::WriteAllText((Join-Path $zrodlo 'inny.txt'),'Inna zawartość')
    $raport=Join-Path $katalogAplikacji 'proba-trwalosci.json'
    Uruchom-Kontrole @('--proba-zapisu',('"'+$zrodlo+'"'))
    $zapis=Get-Content -LiteralPath $raport -Encoding UTF8 -Raw | ConvertFrom-Json
    if($zapis.pliki -ne 3 -or $zapis.grupy -ne 1 -or $zapis.lokalizacje -ne 2 -or $zapis.skany -ne 1 -or $zapis.integralnosc -ne 'ok'){
        throw 'Pierwszy skan nie zapisał oczekiwanej grupy duplikatów.'
    }
    Uruchom-Kontrole @('--proba-odczytu')
    $odczyt=Get-Content -LiteralPath $raport -Encoding UTF8 -Raw | ConvertFrom-Json
    if($odczyt.pliki -ne 3 -or $odczyt.grupy -ne 1 -or $odczyt.lokalizacje -ne 2 -or $odczyt.integralnosc -ne 'ok'){
        throw 'Drugi proces nie odtworzył trzech plików i grupy z dwiema lokalizacjami.'
    }
    if($odczyt.skany -ne 0 -or $odczyt.probki -ne 0 -or $odczyt.hashe -ne 0){
        throw 'Przywrócenie wyników uruchomiło dodatkowy skan lub odczyt zawartości.'
    }
    Sprawdz-Uruchomienie
    # Automatyczne odświeżanie dotyczy tylko nazwanego profilu. Ostatni ręczny wybór zostaje osobno.
    $profil=[ordered]@{Nazwa='Start';Zakresy=@($zrodlo);Wykluczenia=@();PelneHashe=$true}
    $reczny=[ordered]@{Nazwa='Ręczny';Zakresy=@((Join-Path $zrodlo 'kopie'));Wykluczenia=@();PelneHashe=$true}
    $wyglad=Join-Path $katalogAplikacji 'wyglad.json'
    [ordered]@{ProfileSkanowania=@($profil,$reczny);ProfilStartowy='Start';OdswiezPrzyStarcie=$true;OstatniSkan=$reczny} |
        ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $wyglad -Encoding UTF8
    [IO.File]::WriteAllText((Join-Path $zrodlo 'dodatkowy.txt'),'Plik dodany przed uruchomieniem profilu startowego')
    Sprawdz-Uruchomienie
    Uruchom-Kontrole @('--proba-odczytu')
    $poStarcie=Get-Content -LiteralPath $raport -Encoding UTF8 -Raw | ConvertFrom-Json
    $ustawienia=Get-Content -LiteralPath $wyglad -Encoding UTF8 -Raw | ConvertFrom-Json
    if($poStarcie.pliki -ne 4 -or $poStarcie.grupy -ne 1 -or $ustawienia.OstatniSkan.Nazwa -ne 'Ręczny' -or $ustawienia.ProfileSkanowania.Count -ne 2){
        throw 'Profil startowy nie odświeżył właściwego zakresu lub zmienił ostatni wybór.'
    }

    $baza=Join-Path $katalogAplikacji 'dane\indeks.sqlite'
    $plik=Get-Item -LiteralPath $baza
    $plik.IsReadOnly=$true
    try{Sprawdz-Odmowe @('--proba-zapisu',('"'+$zrodlo+'"')) $baza}
    finally{$plik.IsReadOnly=$false}
    $uszkodzony=Join-Path $katalogAplikacji 'dane\uszkodzony.sqlite'
    [IO.File]::WriteAllText($uszkodzony,'To nie jest baza SQLite')
    $konfiguracjaProby=Join-Path $katalogAplikacji 'konfiguracja.json'
    $pierwotna=[IO.File]::ReadAllBytes($konfiguracjaProby)
    try{
        $dane=Get-Content -LiteralPath $konfiguracjaProby -Encoding UTF8 -Raw | ConvertFrom-Json
        $dane.plikBazy='dane\uszkodzony.sqlite'
        $dane | ConvertTo-Json | Set-Content -LiteralPath $konfiguracjaProby -Encoding UTF8
        Sprawdz-Odmowe @('--proba-odczytu') $uszkodzony
    }finally{[IO.File]::WriteAllBytes($konfiguracjaProby,$pierwotna)}
    return [ordered]@{zapis=$zapis;odczyt=$odczyt;profil_startowy=$true;tylko_odczyt=$true;ochrona_uszkodzonej_bazy=$true}
}
try{
& (Join-Path $PSScriptRoot 'buduj.ps1') -KatalogDocelowy $katalogAplikacji
foreach($nazwa in $plikiProgramu){
    if(-not (Test-Path -LiteralPath (Join-Path $katalogAplikacji $nazwa))){throw ('Brakuje: '+$nazwa)}
}
if(Test-Path -LiteralPath (Join-Path $katalogAplikacji 'dane')){throw 'Build utworzył katalog dane w pustej instalacji.'}
$konfiguracja=Get-Content -LiteralPath (Join-Path $katalogAplikacji 'konfiguracja.json') -Raw | ConvertFrom-Json
if([IO.Path]::IsPathRooted($konfiguracja.plikBazy)){throw 'Ścieżka bazy nie jest względna.'}
[xml]$konfiguracjaRuntime=Get-Content -LiteralPath (Join-Path $katalogAplikacji 'Foldex.exe.config') -Raw
if($konfiguracjaRuntime.configuration.startup.supportedRuntime.sku -ne '.NETFramework,Version=v4.8'){throw 'Niepoprawny runtime.'}
Sprawdz-Uruchomienie
# Świeża instalacja nie potrzebuje plików indeksu do pierwszego skanu.
if(Test-Path -LiteralPath (Join-Path $katalogAplikacji 'dane')){throw 'Zwykłe uruchomienie zapisało pliki robocze w katalogu dane.'}
$zbedne=@(Get-ChildItem -LiteralPath $katalogAplikacji -File | Where-Object {$_.Name -notin ($plikiProgramu+'wyglad.json')})
if($zbedne.Count -ne 0){throw ('Zwykłe uruchomienie zostawiło pliki: '+(($zbedne|ForEach-Object Name) -join ', '))}
$trwalosc=Sprawdz-Trwalosc
Uruchom-Kontrole @('--test')
$indeks=Get-Content -LiteralPath (Join-Path $katalogAplikacji 'test-indeks.json') -Raw | ConvertFrom-Json
if($indeks.pliki -ne 0 -or $indeks.foldery -ne 0 -or $indeks.integralnosc -ne 'ok'){throw 'Nowy indeks nie jest pusty lub poprawny.'}
Sprawdz-Uruchomienie
$katalogDanych=Join-Path $katalogProby 'dane-sztuczne'
New-Item -ItemType Directory -Path $katalogDanych | Out-Null
[IO.File]::WriteAllText((Join-Path $katalogDanych 'proba.txt'),'Dane wyłącznie smoke testu.')
Uruchom-Kontrole @('--test-skan',('"'+$katalogDanych+'"'))
Uruchom-Kontrole @('--test')
$indeks=Get-Content -LiteralPath (Join-Path $katalogAplikacji 'test-indeks.json') -Raw | ConvertFrom-Json
if($indeks.pliki -ne 1 -or $indeks.foldery -ne 1 -or $indeks.integralnosc -ne 'ok'){throw 'Pierwszy skan nie działa na nowym indeksie.'}
$skrotBazy=(Get-FileHash -LiteralPath (Join-Path $katalogAplikacji $konfiguracja.plikBazy)).Hash
$skrotKonfiguracji=(Get-FileHash -LiteralPath (Join-Path $katalogAplikacji 'konfiguracja.json')).Hash
& (Join-Path $PSScriptRoot 'buduj.ps1') -KatalogDocelowy $katalogAplikacji
if((Get-FileHash -LiteralPath (Join-Path $katalogAplikacji $konfiguracja.plikBazy)).Hash -ne $skrotBazy -or (Get-FileHash -LiteralPath (Join-Path $katalogAplikacji 'konfiguracja.json')).Hash -ne $skrotKonfiguracji){throw 'Ponowny build zmienił indeks lub konfigurację.'}
Sprawdz-Uruchomienie
$wynik=[ordered]@{sukces=$true;katalog=$katalogAplikacji;pusty_start=$true;ponowny_start=$true;pierwszy_skan=$true;trwalosc=$trwalosc;build_zachowuje_dane=$true}
$wynik | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $katalogProby 'wynik.json') -Encoding UTF8
}catch{
    $bladProby=$_
    Set-ZnacznikNieudanejProby $katalogProby ($bladProby | Out-String)
    Add-HistoriaTestow 'smoke' $false $zegarProby.Elapsed.TotalSeconds $bladProby.Exception.Message
    Limit-NieudaneProbyTestowe 'smoke' $(if($ZachowajArtefakty){3}else{0})
    if(Test-Path -LiteralPath $katalogProby){Write-Warning ('Nieudana próba zostaje do analizy: '+$katalogProby)}
    throw
}
Add-HistoriaTestow 'smoke' $true $zegarProby.Elapsed.TotalSeconds 'pusty start, odczyt grupy bez skanu po restarcie, build zachowuje dane'
if(-not $ZachowajArtefakty){$null=Remove-KatalogProbyTestowej $katalogProby 'smoke'}
Write-Output ($wynik | ConvertTo-Json -Depth 4)
