# Pomiar Release w osobnej kopii. Parametr -Zrodla pozwala porównać dwie wersje programu.
param([string]$Zrodla=$PSScriptRoot)
$ErrorActionPreference='Stop'
$proba=Join-Path (Split-Path -Parent $PSScriptRoot) ('build\pomiary-foldex\'+[Guid]::NewGuid().ToString('N'))
$kopia=Join-Path $proba 'src'
$aplikacja=Join-Path $proba 'aplikacja'
New-Item -ItemType Directory -Path $kopia -Force | Out-Null
Get-ChildItem -LiteralPath $Zrodla -File | Where-Object { $_.Extension -in @('.cs','.manifest','.ico','.config','.xaml') -or $_.Name -in @('buduj.ps1','konfiguracja.json') } | Copy-Item -Destination $kopia
$program=Get-Content -LiteralPath (Join-Path $kopia 'Program.cs') -Raw -Encoding UTF8
if($program -notmatch 'namespace\s+(\w+)\s*\{'){throw 'Nie rozpoznano przestrzeni nazw programu.'}
$przestrzen=$Matches[1]
# Wyłącznie w kopii podmieniamy zestaw --testy. Okno działa poza ekranem jak w testach WPF.
$plikBazy=Join-Path $kopia 'Baza.cs'
$baza=Get-Content -LiteralPath $plikBazy -Raw -Encoding UTF8
$sygnatura='public List<object[]> Zapytaj(string sql,params object[] argumenty) {'
if(-not $baza.Contains($sygnatura)){throw 'Nie znaleziono metody wykonywania zapytań.'}
$licznik='if(sql.StartsWith("SELECT g.id,g.lokalizacje FROM lokalizacje_duplikatow",StringComparison.Ordinal)||sql.StartsWith("WITH szukane(nr,sciezka,rozmiar,skrot)",StringComparison.Ordinal))System.Threading.Interlocked.Increment(ref Testy.ZapytaniaOKopie);'
[IO.File]::WriteAllText($plikBazy,$baza.Replace($sygnatura,$sygnatura+$licznik),[Text.UTF8Encoding]::new($true))
$pomiar=@'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace PRZESTRZEN {
public static class Testy {
    public static int ZapytaniaOKopie;
    public static void Uruchom(){
        var aplikacja=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        string folder=Path.Combine(Program.Katalog,"syntetyczne");
        OperacjePlikowe.KatalogTestowy=folder;
        using(var baza=new Baza(Program.Indeks,true)){
            baza.Wykonaj("BEGIN");
            baza.Wykonaj("WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<25000) INSERT INTO grupy_duplikatow SELECT i,printf('%064x',i),i,2,2,i*2,i,0 FROM n");
            foreach(string nazwa in new[]{"a","b"}){
                baza.Wykonaj("INSERT INTO lokalizacje_duplikatow SELECT id,? || id || '.txt',? FROM grupy_duplikatow",Path.Combine(folder,nazwa),folder);
            }
            baza.Wykonaj("INSERT INTO pliki(sciezka,folder,rozmiar,zmiana,typ,sha256) SELECT l.sciezka,l.folder,g.rozmiar,1,'Dokument',g.sha256 FROM lokalizacje_duplikatow l JOIN grupy_duplikatow g ON l.grupa=g.id");
            baza.Wykonaj("COMMIT");
        }
        var okno=new OknoGlowne();
        try{okno.ZmierzWidoki();}finally{okno.Okno.Close();}
    }
}
public sealed partial class OknoGlowne {
    // Czekamy na aktywną wersję wyników i układ WPF. Nie czekamy na pobranie miniatur.
    double MierzWidok(Action akcja){
        var zegar=Stopwatch.StartNew();
        akcja();
        var ramka=new DispatcherFrame();
        DispatcherHookEventHandler sprawdz=(s,e)=>{if(wczytanaWersja==wersja)ramka.Continue=false;};
        Okno.Dispatcher.Hooks.OperationCompleted+=sprawdz;
        try{if(wczytanaWersja!=wersja)Dispatcher.PushFrame(ramka);}
        finally{Okno.Dispatcher.Hooks.OperationCompleted-=sprawdz;}
        Okno.UpdateLayout();
        return Math.Round(zegar.Elapsed.TotalMilliseconds,2);
    }
    public void ZmierzWidoki(){
        Okno.ShowInTaskbar=false;Okno.ShowActivated=false;Okno.Opacity=0;Program.PozaEkranem(Okno);Okno.Show();
        Oczekuj(()=>wczytanaWersja==wersja);
        var zapytania=new List<int>();
        var sortowanie=new List<double>();var duplikaty=new List<double>();
        for(int i=0;i<6;i++){
            MierzWidok(()=>sekcje.SelectedItem="Największe pliki");
            Testy.ZapytaniaOKopie=0;
            double czasSortowania=MierzWidok(()=>UstawSortowanie("Rozmiar",i%2==0));
            if(ostatnie.Count!=200||ostatnie[0].Rozmiar!=(i%2==0?25000:1))throw new Exception("Niepoprawna kolejność plików.");
            if(i>0)zapytania.Add(Testy.ZapytaniaOKopie);
            double czasDuplikatow=MierzWidok(()=>sekcje.SelectedItem="Potwierdzone duplikaty");
            if(ostatnie.Count!=200||ostatnie[0].Potencjal!=25000)throw new Exception("Niepoprawna strona duplikatów.");
            if(i>0){sortowanie.Add(czasSortowania);duplikaty.Add(czasDuplikatow);}
        }
        string zakres=Path.GetFullPath(Path.Combine(Program.Katalog,"..","skan"));
        Directory.CreateDirectory(zakres);
        for(int i=0;i<300;i++)File.WriteAllBytes(Path.Combine(zakres,i+".bin"),BitConverter.GetBytes(i%150));
        Program.Indeks=Path.Combine(Program.Katalog,"dane","oddzielny-skan.sqlite");
        Baza.UtworzPustyIndeks(Program.Indeks);
        var opoznienia=new List<double>();
        var pokaz=Program.OgranicznikPostepu(tekst=>Okno.Dispatcher.BeginInvoke(new Action(()=>stan.Text=tekst)));
        var skan=Task.Run(()=>{
            var zegar=Stopwatch.StartNew();
            do{Skaner.Skanuj(zakres,true,CancellationToken.None,pokaz);}while(zegar.ElapsedMilliseconds<2000);
        });
        var probki=Task.Run(()=>{
            do{
                var czas=Stopwatch.StartNew();
                Okno.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>opoznienia.Add(Math.Round(czas.Elapsed.TotalMilliseconds,2))));
                Thread.Sleep(20);
            }while(!skan.IsCompleted);
        });
        var ramka=new DispatcherFrame();
        probki.ContinueWith(t=>Okno.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>ramka.Continue=false)));
        Dispatcher.PushFrame(ramka);
        skan.GetAwaiter().GetResult();probki.GetAwaiter().GetResult();
        opoznienia.Sort();
        var wynik=new {zapytania_o_kopie=zapytania,sortowanie_ms=sortowanie,duplikaty_ms=duplikaty,mediana_sortowania_ms=sortowanie.OrderBy(t=>t).ElementAt(2),
            mediana_duplikatow_ms=duplikaty.OrderBy(t=>t).ElementAt(2),probki=opoznienia.Count,
            p95_ms=opoznienia[(int)Math.Ceiling(opoznienia.Count*.95)-1],maksimum_ms=opoznienia.Last()};
        File.WriteAllText(Path.Combine(Program.Katalog,"pomiary.json"),Program.Json.Serialize(wynik));
    }
}
}
'@
[IO.File]::WriteAllText((Join-Path $kopia 'Testy.cs'),$pomiar.Replace('PRZESTRZEN',$przestrzen),[Text.UTF8Encoding]::new($true))
& (Join-Path $kopia 'buduj.ps1') -KatalogDocelowy $aplikacja -Tryb Release
$exe=Get-ChildItem -LiteralPath $aplikacja -Filter '*.exe' -File | Select-Object -ExpandProperty FullName
$proces=Start-Process -FilePath $exe -ArgumentList '--testy' -WorkingDirectory $aplikacja -WindowStyle Hidden -PassThru
if(-not $proces.WaitForExit(120000)){$proces.Kill();throw 'Przekroczono czas pomiarów.'}
if($proces.ExitCode -ne 0){throw "Błąd pomiarów w $aplikacja."}
Get-Content -LiteralPath (Join-Path $aplikacja 'pomiary.json') -Encoding UTF8
