using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Foldex {
internal static class Nosniki {
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool GetVolumeNameForVolumeMountPoint(string korzen,StringBuilder nazwa,int rozmiar);

    // Litera służy wyłącznie do odszukania nośnika. Przywracamy dane według identyfikatora woluminu.
    internal static string Id(string sciezka){
        var nazwa=new StringBuilder(128);
        string korzen=Path.GetPathRoot(sciezka);
        return GetVolumeNameForVolumeMountPoint(korzen,nazwa,nazwa.Capacity)?nazwa.ToString():"";
    }
    sealed class Stan {
        public string Indeks;
        public Dictionary<string,string> Dyski=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Odlaczone=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string,string> Daty=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        public string Opis="";
    }
    static volatile Stan stan=new Stan();
    static bool Aktywny(Stan dane){return dane.Indeks==Program.Indeks&&dane.Indeks!=null;}
    internal static string OstatniSkan {get{var dane=stan;return Aktywny(dane)?dane.Opis:"";}}
    internal static string[] Odlaczone {get{var dane=stan;return Aktywny(dane)?dane.Odlaczone.ToArray():new string[0];}}
    internal static bool Odlaczony(string sciezka){
        var dane=stan;
        return Aktywny(dane)&&dane.Odlaczone.Count>0&&sciezka!=null&&sciezka.Length>=3&&dane.Odlaczone.Contains(sciezka.Substring(0,3));
    }
    static bool TenSam(string korzen,string id){
        if(id.StartsWith("nr:",StringComparison.Ordinal))return id=="nr:"+Skaner.Tozsamosc(korzen)[0];
        return id!=""&&id==Id(korzen);
    }
    internal static bool Dostepny(string sciezka){
        if(String.IsNullOrEmpty(sciezka)||sciezka.Length<3)return false;
        var dane=stan;string id;
        return !Aktywny(dane)||!dane.Dyski.TryGetValue(sciezka.Substring(0,3),out id)||TenSam(sciezka.Substring(0,3),id);
    }
    internal static string Opis(string sciezka){
        var dane=stan;if(!Aktywny(dane)||String.IsNullOrEmpty(sciezka))return "";
        string data="",adres=sciezka;
        while(!String.IsNullOrEmpty(adres)){
            if(dane.Daty.TryGetValue(adres,out data))break;
            adres=Path.GetDirectoryName(adres);
        }
        return (Odlaczony(sciezka)?" · Odłączony":"")+(String.IsNullOrEmpty(data)?"":" · Skan "+data);
    }
    internal static void SprawdzDostep(string sciezka){
        if(!Dostepny(sciezka))throw new IOException("Dysk odłączony lub zmieniony. Podłącz poprzedni nośnik.");
        if(!System.Text.RegularExpressions.Regex.IsMatch(sciezka,@"^[a-zA-Z]:\\")||sciezka.IndexOf(':',2)>=0)
            throw new IOException("Wymagana jest lokalna ścieżka pliku.");
        for(string adres=Path.GetFullPath(sciezka);adres!=null;adres=Path.GetDirectoryName(adres)){
            if((File.GetAttributes(adres)&(FileAttributes.ReparsePoint|FileAttributes.Offline|(FileAttributes)0x440000))!=0)
                throw new IOException("Pominięto dowiązanie lub element wymagający pobrania.");
        }
    }
    internal static void SprawdzElement(Wiersz w){
        if(w.Nieaktualny)throw new IOException("Nieaktualny wynik skanu. Odśwież folder.");
        SprawdzDostep(w.Sciezka);
        if(w.Rodzaj!="plik"||!w.WIndeksie)return;
        var plik=new FileInfo(w.Sciezka);
        if(!plik.Exists||plik.Length!=w.Rozmiar||(plik.LastWriteTimeUtc-Program.Epoka).TotalSeconds!=w.Zmiana)
            throw new IOException("Plik zmienił się od skanu. Odśwież jego folder.");
        using(var baza=new Baza(Program.Indeks,false)){
            var wynik=baza.Zapytaj("SELECT urzadzenie,tozsamosc FROM pliki WHERE sciezka=?",w.Sciezka);
            if(wynik.Count==0)throw new IOException("Nieaktualny wynik skanu.");
            if(Convert.ToString(wynik[0][1])!=""&&Convert.ToString(wynik[0][1])!="0"){
                var obecny=Skaner.Tozsamosc(w.Sciezka);
                if(obecny[0]!=Convert.ToString(wynik[0][0])||obecny[1]!=Convert.ToString(wynik[0][1]))
                    throw new IOException("Inny plik pod zapisaną ścieżką. Odśwież folder.");
            }
        }
    }
    internal static bool CzyZmienione(){
        var dane=stan;
        return Aktywny(dane)&&dane.Dyski.Any(p=>dane.Odlaczone.Contains(p.Key)==TenSam(p.Key,p.Value));
    }
    internal static void Przygotuj(Baza baza){
        baza.Wykonaj("CREATE TABLE IF NOT EXISTS skany(sciezka TEXT COLLATE NOCASE PRIMARY KEY,wolumin TEXT NOT NULL,koniec REAL NOT NULL,niepelny INTEGER NOT NULL)");
    }
    internal static void Zapisz(Baza baza,string sciezka,string id,bool niepelny){
        Przygotuj(baza);
        if(id!=Id(sciezka))throw new IOException("Nośnik odłączono w trakcie skanowania.");
        // Datę podfolderu zastępuje nowy skan rodzica tylko wtedy, gdy podfolder udało się odczytać.
        baza.Wykonaj("DELETE FROM skany WHERE sciezka>? AND sciezka<? AND sciezka IN(SELECT sciezka FROM widok_folderow WHERE uwagi='' AND sciezka>? COLLATE NOCASE AND sciezka<? COLLATE NOCASE)",
            Program.ZakresOd(sciezka),Program.ZakresDo(sciezka),Program.ZakresOd(sciezka),Program.ZakresDo(sciezka));
        baza.Wykonaj("INSERT OR REPLACE INTO skany VALUES(?,?,?,?)",sciezka,id,(DateTime.UtcNow-Program.Epoka).TotalSeconds,niepelny);
    }
    internal static void Wczytaj(Baza baza){
        var dane=new Stan {Indeks=Program.Indeks};
        if(baza.Wartosc("SELECT 1 FROM sqlite_master WHERE type='table' AND name='skany'")==null){
            // Starsze indeksy zawierają numer woluminu przy zidentyfikowanych plikach.
            // Nie otwieramy żadnego z tych plików i nie przypisujemy dysku według samej litery.
            baza.Wykonaj("BEGIN IMMEDIATE");
            try{
                Przygotuj(baza);
                baza.Wykonaj("INSERT OR IGNORE INTO skany SELECT f.sciezka,coalesce(d.numer,''),f.ostatni_skan,1 "+
                    "FROM widok_folderow f LEFT JOIN (SELECT substr(sciezka,1,3) AS korzen,'nr:'||min(urzadzenie) AS numer FROM pliki "+
                    "WHERE urzadzenie NOT IN ('','0') GROUP BY korzen HAVING min(urzadzenie)=max(urzadzenie)) d "+
                    "ON d.korzen=substr(f.sciezka,1,3) COLLATE NOCASE WHERE f.ostatni_skan>0 AND NOT EXISTS(SELECT 1 FROM widok_folderow p WHERE p.sciezka=f.rodzic)");
                baza.Wykonaj("COMMIT");
            }catch{baza.Wykonaj("ROLLBACK");throw;}
        }
        foreach(var wpis in baza.Zapytaj("SELECT sciezka,wolumin,koniec,niepelny FROM skany ORDER BY koniec DESC")){
            string adres=(string)wpis[0],id=(string)wpis[1],korzen=Path.GetPathRoot(adres);
            string czas=Program.Data(Convert.ToDouble(wpis[2]))+(Convert.ToInt64(wpis[3])!=0?" (niepełny)":"");
            dane.Daty[adres]=czas;
            if(dane.Opis=="")dane.Opis="Ostatni skan "+czas+"  •  ";
            if(dane.Dyski.ContainsKey(korzen))continue;
            dane.Dyski.Add(korzen,id);
            if(!TenSam(korzen,id))dane.Odlaczone.Add(korzen);
        }
        foreach(var wpis in baza.Zapytaj("SELECT f.sciezka,f.ostatni_skan FROM zdarzenia z JOIN widok_folderow f ON f.sciezka=z.sciezka "+
            "WHERE z.rodzaj IN ('blad_odczytu_folderu','niskopriorytetowy_pominiety','pominiety_link_lub_chmura') AND f.ostatni_skan>0 AND f.uwagi<>''"))
            dane.Daty[(string)wpis[0]]=Program.Data(Convert.ToDouble(wpis[1]))+" (nie odświeżono)";
        stan=dane;
    }
}

public sealed partial class OknoGlowne {
    internal void ObserwujNosniki(){
        bool trwa=false;
        var zegar=new System.Windows.Threading.DispatcherTimer {Interval=TimeSpan.FromSeconds(1)};
        zegar.Tick+=async (s,e)=>{
            if(zajety||trwa)return;
            zegar.Stop();trwa=true;
            try{
                if(await System.Threading.Tasks.Task.Run(()=>Nosniki.CzyZmienione())&&!zajety){
                    await System.Threading.Tasks.Task.Run(()=>Skaner.PrzywrocWyniki());
                    OdswiezListe();
                }
                ZaladujDyski();
            }catch(Exception blad){stan.Text=blad.Message;}
            finally{trwa=false;}
        };
        Okno.SourceInitialized+=(s,e)=>{
            var zrodlo=(System.Windows.Interop.HwndSource)System.Windows.PresentationSource.FromVisual(Okno);
            zrodlo.AddHook(delegate(IntPtr okno,int wiadomosc,IntPtr rodzaj,IntPtr parametr,ref bool obsluzona){
                if(wiadomosc==0x0219)zegar.Start(); // WM_DEVICECHANGE
                return IntPtr.Zero;
            });
        };
        Okno.Closed+=(s,e)=>zegar.Stop();
    }
}
}
