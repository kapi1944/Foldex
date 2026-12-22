$ErrorActionPreference='Stop'
$katalogAplikacji=Split-Path -Parent $PSScriptRoot
$wyniki=[Collections.Generic.List[object]]::new()
foreach($plik in @((Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.ps1'),(Get-ChildItem -LiteralPath $katalogAplikacji -Filter '*.ps1')) | ForEach-Object {$_}){
    $tokeny=$null;$bledy=$null
    [Management.Automation.Language.Parser]::ParseFile($plik.FullName,[ref]$tokeny,[ref]$bledy) | Out-Null
    if($bledy.Count -gt 0){throw ($plik.Name+': '+($bledy.Message -join '; '))}
    $wyniki.Add([ordered]@{plik=$plik.Name;parser_powershell='OK'})
}
$xml=[xml]([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Interfejs.xaml')))
$nazwy=@($xml.SelectNodes('//*[@*[local-name()="Name"]]') | ForEach-Object {$_.GetAttribute('Name','http://schemas.microsoft.com/winfx/2006/xaml')})
if(@($nazwy | Group-Object | Where-Object Count -gt 1).Count -gt 0){throw 'Powtórzone nazwy kontrolek XAML.'}
# Dopuszczone są tylko sprawdzone wywołania w konkretnych metodach.
# Kolejna operacja, także w tej samej metodzie, wymaga ponownego przeglądu.
$dozwolone=@{
    'Kafelki.cs/Zapisz'=@('File.Replace(tymczasowy,cel,null)','File.Move(tymczasowy,cel)','File.Delete(tymczasowy)')
    'MiejsceAplikacji.cs/WyczyscMiniatury'=@('File.Delete(plik)')
    'MiejsceAplikacji.cs/WyczyscPamiecHashy'=@('File.Delete(plik)')
    'TestySkanera.cs/NiedostepnyFolder'=@('File.Delete(ukryty)')
    'TestySkanera.cs/PamiecPolecen'=@('File.Delete(plik)','File.Delete(plik+"-wal")','File.Delete(plik+"-shm")')
    'TestySkanera.cs/UpsertIRezerwa'=@('File.Delete(Path.Combine(zrodla,"b.bin"))')
}
foreach($plik in Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs'){
    $kod=[IO.File]::ReadAllText($plik.FullName)
    $czysty=[regex]::Replace($kod,'@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|''(?:\\.|[^''\\])*''|//[^\r\n]*|/\*[\s\S]*?\*/','')
    foreach($para in @(@('{','}'),@('(',')'),@('[',']'))){
        $otwarte=[regex]::Matches($czysty,[regex]::Escape($para[0])).Count
        $zamkniete=[regex]::Matches($czysty,[regex]::Escape($para[1])).Count
        if($otwarte -ne $zamkniete){throw ('Niezgodne nawiasy '+$plik.Name+' '+$para[0])}
    }
    $operacje=@()
    foreach($wywolanie in [regex]::Matches($kod,'\b(?:File|Directory)\s*\.\s*(?:Delete|Move|Replace)\s*\([^;\r\n]*?\)(?=\s*;)|\b(?:File|Directory)\s*\.\s*(?:Delete|Move|Replace)\s*\(')){
        $metody=[regex]::Matches($kod.Substring(0,$wywolanie.Index),'(?m)^    (?:\w+ )*(\w+)\s*\([^;\r\n]*\)\s*\{')
        $metoda=if($metody.Count){$metody[$metody.Count-1].Groups[1].Value}else{''}
        $klucz=$plik.Name+'/'+$metoda
        if($dozwolone[$klucz] -cnotcontains $wywolanie.Value -or $operacje -ccontains ($klucz+' '+$wywolanie.Value)){
            throw ('Niedozwolona operacja plikowa w '+$klucz+' — '+$wywolanie.Value)
        }
        $operacje+=$klucz+' '+$wywolanie.Value
    }
    if([regex]::Matches($czysty,'\b(?:File|Directory)\s*\.\s*(?:Delete|Move|Replace)\s*\(').Count -ne $operacje.Count){
        throw ('Niejednoznaczna operacja plikowa w '+$plik.Name)
    }
    foreach($dopasowanie in [regex]::Matches($kod,'Kontrolka<[^>]+>\("([^"]+)"\)')){
        if($nazwy -notcontains $dopasowanie.Groups[1].Value){throw ('Brak kontrolki XAML: '+$dopasowanie.Groups[1].Value)}
    }
    $wyniki.Add([ordered]@{plik=$plik.Name;nawiasy='OK';usuwanie_lub_przenoszenie=$operacje;sha256=(Get-FileHash -LiteralPath $plik.FullName -Algorithm SHA256).Hash})
}
$stan=[ordered]@{utc=[DateTime]::UtcNow.ToString('o');wyniki=$wyniki;xml='Poprawny XML; nie jest to test runtime WPF';kompilacja_wykonana=$false;uwaga='Kontrole tekstowe i parser PowerShell nie potwierdzają kompilacji C#, poprawności COM, wykonania zapytań SQL ani działania interakcji GUI.'}
[IO.File]::WriteAllText((Join-Path $katalogAplikacji 'analiza-statyczna.json'),($stan | ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($true))
Write-Output 'Analiza statyczna zakończona; kompilacja i testy runtime pozostają oddzielnym etapem.'
