using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LauncherFoldex {
public static class TestyLaunchera {
    static void Wymagaj(bool warunek,string opis){if(!warunek)throw new InvalidOperationException("TEST LAUNCHERA: "+opis);}
    // Pliki -shm i -wal to część żywej bazy SQLite otwartej przez uruchomioną aplikację: zmieniają się
    // i bywają zablokowane podczas działania, więc nie należą do migawki wydania.
    static bool PlikSqlitePomocniczy(string p){return p.EndsWith("-shm",StringComparison.OrdinalIgnoreCase)||p.EndsWith("-wal",StringComparison.OrdinalIgnoreCase);}
    static Dictionary<string,string> PlikiRelease(string katalog){return Directory.GetFiles(katalog,"*",SearchOption.AllDirectories).Where(p=>!PlikSqlitePomocniczy(p)).ToDictionary(p=>p.Substring(katalog.Length),WydanieLokalne.SkrotPliku);}
    static bool Jednakowe(Dictionary<string,string> przed,Dictionary<string,string> po){return przed.Count==po.Count&&przed.All(p=>po.ContainsKey(p.Key)&&po[p.Key]==p.Value);}
    static void SprawdzOchroneProcesu(WydanieLokalne wydanie,string plik){
        using(var proces=Process.Start(new ProcessStartInfo(plik){WorkingDirectory=wydanie.KatalogRelease,UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden})){
            try{
                var zegar=Stopwatch.StartNew();
                while(zegar.ElapsedMilliseconds<10000){
                    proces.Refresh();if(proces.HasExited)throw new Exception("Testowa aplikacja nie uruchomiła się.");
                    if(proces.MainWindowHandle!=IntPtr.Zero)break;
                    Thread.Sleep(100);
                }
                Wymagaj(proces.MainWindowHandle!=IntPtr.Zero,"Okno testowego Release");
                var przed=PlikiRelease(wydanie.KatalogRelease);
                var dziala=wydanie.Przygotuj(true,s=>{throw new Exception("Nie budujemy uruchomionej aplikacji.");}).GetAwaiter().GetResult();
                Wymagaj(dziala.Blad==null&&dziala.Powod=="uruchomiona"&&Jednakowe(przed,PlikiRelease(wydanie.KatalogRelease)),"Uruchomiony EXE pozostaje nietknięty");
            }finally{
                if(!proces.HasExited){proces.CloseMainWindow();if(!proces.WaitForExit(10000)){proces.Kill();proces.WaitForExit();throw new TimeoutException("Testowe okno nie zamknęło się poprawnie.");}}
            }
        }
    }
    static void SprawdzDane(WydanieLokalne wydanie,string argumenty){
        using(var proces=Process.Start(new ProcessStartInfo(wydanie.PlikExe,argumenty){
            WorkingDirectory=wydanie.KatalogRelease,UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden})){
            if(!proces.WaitForExit(30000)){proces.Kill();throw new TimeoutException("Przekroczono czas kontroli indeksu.");}
            Wymagaj(proces.ExitCode==0,"Odczyt lub zapis danych testowych");
        }
        var wynik=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(
            File.ReadAllText(Path.Combine(wydanie.KatalogRelease,"proba-trwalosci.json")));
        Wymagaj(Convert.ToInt32(wynik["grupy"])==1&&Convert.ToInt32(wynik["lokalizacje"])==2&&
                Convert.ToString(wynik["integralnosc"])=="ok","Dwie lokalizacje duplikatu w spójnej bazie");
        if(argumenty=="--proba-odczytu")Wymagaj(Convert.ToInt32(wynik["skany"])==0,"Odtworzenie wyników bez skanu");
    }
    static void SprawdzMigracje(WydanieLokalne wydanie){
        const string nazwa="MapaDyskow.exe";
        string katalog=wydanie.KatalogRelease,staryExe=Path.Combine(katalog,nazwa);
        File.Move(wydanie.PlikExe,staryExe);File.Move(wydanie.PlikExe+".config",staryExe+".config");
        var zapis=new JavaScriptSerializer();var stan=wydanie.OdczytajStan();
        File.WriteAllText(Path.Combine(katalog,"stan-wydania.json"),zapis.Serialize(new {stan.version,sourceHash="starsza-wersja",stan.builtAt,stan.exeSha256}));
        Wymagaj(wydanie.PoprawneWydanie(),"Rozpoznawanie poprzedniego wydania");
        SprawdzOchroneProcesu(wydanie,staryExe);

        string dziennik=Path.Combine(katalog,"transakcja.json"),kopia=Path.Combine(katalog,"poprzednie","test-migracji");
        Directory.CreateDirectory(kopia);
        var transakcja=new TransakcjaWydania {Kopia=kopia,Pliki=new List<string>{nazwa,nazwa+".config","konfiguracja.json"},Poprzednie=new List<string>{nazwa,nazwa+".config"}};
        File.Copy(staryExe,Path.Combine(kopia,nazwa));
        File.WriteAllText(dziennik,zapis.Serialize(transakcja));
        File.WriteAllText(staryExe,"Niedokończona aktualizacja");
        var przed=PlikiRelease(katalog);
        var blad=wydanie.Przygotuj(false,wydanie.ZapiszLog).GetAwaiter().GetResult();
        Wymagaj(blad.Blad!=null&&Jednakowe(przed,PlikiRelease(katalog)),"Niepełna kopia nie powoduje częściowego odzyskania");
        File.Copy(staryExe+".config",Path.Combine(kopia,nazwa+".config"));
        var odzyskane=wydanie.Przygotuj(false,wydanie.ZapiszLog).GetAwaiter().GetResult();
        Wymagaj(odzyskane.Blad==null&&wydanie.PoprawneWydanie()&&!File.Exists(dziennik),"Odzyskanie wydania sprzed zmiany nazwy");
        var migracja=wydanie.Przygotuj(true,wydanie.ZapiszLog).GetAwaiter().GetResult();
        Wymagaj(migracja.Zbudowano&&wydanie.PoprawneWydanie()&&File.Exists(wydanie.PlikExe)&&!File.Exists(staryExe)&&!File.Exists(staryExe+".config"),"Migracja do Foldex");
        Wymagaj(Directory.GetFiles(Path.Combine(katalog,"poprzednie"),nazwa,SearchOption.AllDirectories).Length==2,"Kopia poprzedniego EXE po migracji");
        string konfiguracja=wydanie.PlikExe+".config";byte[] zawartosc=File.ReadAllBytes(konfiguracja);
        File.AppendAllText(konfiguracja," ");
        Wymagaj(!wydanie.PoprawneWydanie(),"Kontrola integralności konfiguracji EXE");
        File.WriteAllBytes(konfiguracja,zawartosc);
    }
    public static int Uruchom(string repo){
        string katalog=Path.Combine(repo,"build","testy-launchera",Guid.NewGuid().ToString("N")),proba=Path.Combine(katalog,"repo");Directory.CreateDirectory(Path.Combine(proba,"src"));
        var wyniki=new List<string>();var wydanie=new WydanieLokalne(proba);
        try{
            foreach(string plik in Directory.GetFiles(Path.Combine(repo,"src")))File.Copy(plik,Path.Combine(proba,"src",Path.GetFileName(plik)));
            var pierwszy=wydanie.Przygotuj(true,s=>wydanie.ZapiszLog(s)).GetAwaiter().GetResult();Wymagaj(pierwszy.Blad==null&&pierwszy.Zbudowano&&wydanie.PoprawneWydanie(),"Pierwszy Release");
            // Pierwszy zapis zakłada tabele skanów i filtrów. Od tego momentu porównujemy całe pliki przed i po aktualizacji.
            string zrodla=Directory.CreateDirectory(Path.Combine(proba,"testowe-pliki")).FullName;
            foreach(string nazwa in new[]{"a.txt","b.txt"})File.WriteAllText(Path.Combine(zrodla,nazwa),"Kopia testowa");
            SprawdzDane(wydanie,"--proba-zapisu \""+zrodla+"\"");
            Directory.CreateDirectory(Path.Combine(wydanie.KatalogRelease,"dane","miniatury"));
            File.WriteAllText(Path.Combine(wydanie.KatalogRelease,"dane","miniatury","znacznik.txt"),"Sztuczny cache testowy");
            File.WriteAllText(Path.Combine(wydanie.KatalogRelease,"wyglad.json"),new JavaScriptSerializer().Serialize(new {
                ProfileSkanowania=new[]{new {Nazwa="Próba",Zakresy=new[]{zrodla}}}}));
            string konfiguracja=Path.Combine(wydanie.KatalogRelease,"konfiguracja.json");File.AppendAllText(konfiguracja,Environment.NewLine);var danePrzed=new[]{"dane\\indeks.sqlite","dane\\miniatury\\znacznik.txt","wyglad.json","konfiguracja.json"}.ToDictionary(p=>p,p=>WydanieLokalne.SkrotPliku(Path.Combine(wydanie.KatalogRelease,p)));
            var przed=PlikiRelease(wydanie.KatalogRelease);int liczbaKompilacji=Directory.GetDirectories(Path.Combine(proba,"build","pending")).Length;
            var bezZmian=wydanie.Przygotuj(true,s=>{throw new Exception("Nie powinno być okna builda.");}).GetAwaiter().GetResult();
            Wymagaj(bezZmian.Blad==null&&!bezZmian.Zbudowano&&bezZmian.Powod=="bez-zmian"&&liczbaKompilacji==Directory.GetDirectories(Path.Combine(proba,"build","pending")).Length&&Jednakowe(przed,PlikiRelease(wydanie.KatalogRelease)),"A: brak zmian = zero builda i zmian Release");wyniki.Add("A: PASS — zero builda");
            string zrodlo=Path.Combine(proba,"src","AssemblyInfo.cs");File.AppendAllText(zrodlo,"\n// Poprawna zmiana tylko w kopii testowej.\n",Encoding.UTF8);string staryHash=wydanie.OdczytajStan().sourceHash;
            var aktualizacja=wydanie.Przygotuj(true,s=>wydanie.ZapiszLog(s)).GetAwaiter().GetResult();Wymagaj(aktualizacja.Blad==null&&aktualizacja.Zbudowano&&wydanie.PoprawneWydanie()&&wydanie.OdczytajStan().sourceHash!=staryHash,"B: nowy Release po zmianie");
            foreach(var para in danePrzed)Wymagaj(WydanieLokalne.SkrotPliku(Path.Combine(wydanie.KatalogRelease,para.Key))==para.Value,"B: zachowanie danych i konfiguracji");
            Wymagaj(Directory.GetFiles(Path.Combine(wydanie.KatalogRelease,"poprzednie"),"Foldex.exe",SearchOption.AllDirectories).Length==1,"Kopia ostatniego Release");wyniki.Add("B: PASS — nowy Release, poprzedni zachowany, dane nietknięte");
            SprawdzMigracje(wydanie);
            foreach(var para in danePrzed)Wymagaj(WydanieLokalne.SkrotPliku(Path.Combine(wydanie.KatalogRelease,para.Key))==para.Value,"Migracja zachowuje dane i ustawienia: "+para.Key);
            SprawdzDane(wydanie,"--proba-odczytu");
            wyniki.Add("Migracja do Foldex: PASS — poprzedni proces, niepełna kopia, stary dziennik, dane i konfiguracja");
            przed=PlikiRelease(wydanie.KatalogRelease);File.AppendAllText(zrodlo,"\nTO JEST CELOWY BLAD KOMPILACJI\n",Encoding.UTF8);var blad=wydanie.Przygotuj(true,s=>wydanie.ZapiszLog(s)).GetAwaiter().GetResult();
            Wymagaj(blad.Blad!=null&&Jednakowe(przed,PlikiRelease(wydanie.KatalogRelease))&&wydanie.PoprawneWydanie(),"C: błąd kompilacji nie zmienia żadnego pliku Release");wyniki.Add("C: PASS — Release w całości nietknięty po błędzie kompilacji");
            var wylaczone=wydanie.Przygotuj(false,s=>{throw new Exception("Autobuild wyłączony.");}).GetAwaiter().GetResult();Wymagaj(wylaczone.Blad==null&&!wylaczone.Zbudowano&&wylaczone.Powod=="auto-wylaczone","Autobuild OFF");wydanie.ZapiszUstawienia(new UstawieniaLaunchera {AutomatycznieBuduj=false});Wymagaj(!wydanie.WczytajUstawienia().AutomatycznieBuduj,"Pamięć ustawienia");wyniki.Add("Ustawienia: PASS");
            SprawdzOchroneProcesu(wydanie,wydanie.PlikExe);wyniki.Add("Uruchomiona aplikacja: PASS");
            string kopia=Path.Combine(wydanie.KatalogRelease,"poprzednie","test-odzyskiwania");Directory.CreateDirectory(kopia);
            string plikStanu=Path.Combine(wydanie.KatalogRelease,"stan-wydania.json");File.Copy(plikStanu,Path.Combine(kopia,"stan-wydania.json"));File.WriteAllText(plikStanu,"Przerwana publikacja");
            File.WriteAllText(Path.Combine(wydanie.KatalogRelease,"transakcja.json"),new JavaScriptSerializer().Serialize(new TransakcjaWydania {Kopia=kopia,Pliki=new List<string>{"stan-wydania.json"},Poprzednie=new List<string>{"stan-wydania.json"}}));
            var odzyskane=wydanie.Przygotuj(false,s=>{throw new Exception("Odzyskiwanie nie wymaga builda.");}).GetAwaiter().GetResult();
            Wymagaj(odzyskane.Blad==null&&wydanie.PoprawneWydanie()&&!File.Exists(Path.Combine(wydanie.KatalogRelease,"transakcja.json")),"Odzyskanie przerwanej publikacji");
            foreach(var para in danePrzed)Wymagaj(WydanieLokalne.SkrotPliku(Path.Combine(wydanie.KatalogRelease,para.Key))==para.Value,"Odzyskiwanie zachowuje dane");wyniki.Add("Przerwana publikacja: PASS");
            var aplikacja=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
            try{
                var interfejs=new OknoLaunchera(aplikacja,wydanie,wydanie.WczytajUstawienia());
                typeof(OknoLaunchera).GetMethod("PokazBlad",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(interfejs,new object[]{"Sztuczny błąd testowy"});
                var okno=(Window)typeof(OknoLaunchera).GetField("okno",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(interfejs);okno.UpdateLayout();
                var panel=(StackPanel)okno.Content;var przyciski=panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>().ToArray();
                Wymagaj(przyciski.Length==3&&przyciski[0].Content.ToString()=="Uruchom ostatnią działającą"&&przyciski[0].IsEnabled&&przyciski[1].Content.ToString()=="Pokaż log"&&przyciski[2].Content.ToString()=="Zamknij","Przyciski okna błędu");
                Wymagaj(panel.Children.OfType<TextBlock>().Any(p=>p.Text=="Nie udało się zbudować najnowszej wersji"),"Komunikat okna błędu");
                Wymagaj(panel.Children.OfType<CheckBox>().Single().IsChecked==false,"GUI odczytuje zapisane ustawienie");
                var obraz=new RenderTargetBitmap((int)panel.ActualWidth,(int)panel.ActualHeight,96,96,PixelFormats.Pbgra32);obraz.Render(panel);var zapis=new PngBitmapEncoder();zapis.Frames.Add(BitmapFrame.Create(obraz));using(var plik=File.Create(Path.Combine(katalog,"okno-bledu.png")))zapis.Save(plik);
                wyniki.Add("GUI: PASS — komunikat, przyciski i ustawienie; zrzut PNG");
            }finally{aplikacja.Shutdown();}
            File.WriteAllText(Path.Combine(katalog,"wynik.json"),new JavaScriptSerializer().Serialize(new {sukces=true,testy=wyniki,katalog=proba,log=wydanie.PlikLog}),Encoding.UTF8);return 0;
        }catch(Exception blad){wydanie.ZapiszLog(blad.ToString());File.WriteAllText(Path.Combine(katalog,"wynik.json"),new JavaScriptSerializer().Serialize(new {sukces=false,blad=blad.ToString(),testy=wyniki,log=wydanie.PlikLog}),Encoding.UTF8);return 1;}
    }
}
}
