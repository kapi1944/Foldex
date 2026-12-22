using System;
using System.Collections.Generic;
using System.IO;

namespace Foldex {
sealed class PamiecHashy : IDisposable {
    const int RozmiarPartii=100;
    sealed class Wpis {
        public string Sciezka,Skrot,Wolumin;
        public long Rozmiar,Zmiana;
        public bool Pelny;
    }
    readonly List<Wpis> partia=new List<Wpis>(RozmiarPartii);
    readonly Dictionary<string,string> woluminy=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    Baza baza;

    string Wolumin(string sciezka){
        string korzen=Path.GetPathRoot(sciezka),id;
        if(!woluminy.TryGetValue(korzen,out id))woluminy[korzen]=id=Nosniki.Id(korzen);
        return id;
    }
    void Przygotuj(){
        baza.Wykonaj("CREATE TABLE IF NOT EXISTS hashe(sciezka TEXT NOT NULL,rozmiar INTEGER NOT NULL,zmiana INTEGER NOT NULL,probka TEXT,sha256 TEXT,wolumin TEXT,PRIMARY KEY(sciezka,rozmiar,zmiana)) WITHOUT ROWID");
        // Wpis bez informacji o nośniku nie może potwierdzić zgodności pliku.
        if(!baza.Zapytaj("PRAGMA table_info(hashe)").Exists(r=>Convert.ToString(r[1])=="wolumin"))
            baza.Wykonaj("ALTER TABLE hashe ADD COLUMN wolumin TEXT");
    }

    static readonly string HasheWPamieci=Baza.BazaWPamieci("foldex-hashe");
    public PamiecHashy(){
        // Bez plików roboczych skróty żyją w RAM do zamknięcia programu: ponowny skan w tej samej sesji nie czyta plików od nowa.
        if(Program.BezPlikowRoboczych){
            try{Baza.Utrzymaj(HasheWPamieci);baza=new Baza(HasheWPamieci,true);Przygotuj();}
            catch(InvalidOperationException){Zamknij();}
            return;
        }
        string katalog=Path.GetFullPath(Program.Katalog).TrimEnd('\\')+"\\";
        string dane=Path.Combine(katalog,"dane");
        string sciezka=Path.GetFullPath(Path.Combine(dane,"hashe.sqlite"));
        if(!sciezka.StartsWith(katalog,StringComparison.OrdinalIgnoreCase))return;
        try{
            if(CzyDowiazanie(dane))return;
            foreach(string przyrostek in new[]{"","-journal","-wal","-shm"}){
                string plik=sciezka+przyrostek;
                if(plik.Equals(Program.Indeks,StringComparison.OrdinalIgnoreCase)||CzyDowiazanie(plik))return;
            }
            Directory.CreateDirectory(dane);
            baza=new Baza(sciezka,true);
            baza.Wykonaj("PRAGMA busy_timeout=100");
            baza.Wykonaj("PRAGMA synchronous=FULL");
            Przygotuj();
        }catch(IOException){Zamknij();}
        catch(UnauthorizedAccessException){Zamknij();}
        catch(InvalidOperationException){Zamknij();}
    }

    static bool CzyDowiazanie(string sciezka){
        try{return (File.GetAttributes(sciezka)&FileAttributes.ReparsePoint)!=0;}
        catch(FileNotFoundException){return false;}
        catch(DirectoryNotFoundException){return false;}
    }

    public string Pobierz(string sciezka,long rozmiar,long zmiana,bool pelny){
        if(baza==null)return null;
        try{
            string id=Wolumin(sciezka);
            if(id=="")return null;
            string kolumna=pelny?"sha256":"probka";
            return baza.Wartosc("SELECT "+kolumna+" FROM hashe WHERE sciezka=? AND rozmiar=? AND zmiana=? AND wolumin=?",sciezka,rozmiar,zmiana,id) as string;
        }catch(InvalidOperationException){Zamknij();return null;}
    }

    public void Dodaj(string sciezka,long rozmiar,long zmiana,bool pelny,string skrot){
        if(baza==null)return;
        string id=Wolumin(sciezka);
        if(id=="")return;
        partia.Add(new Wpis {Sciezka=sciezka,Wolumin=id,Rozmiar=rozmiar,Zmiana=zmiana,Pelny=pelny,Skrot=skrot});
        if(partia.Count==RozmiarPartii)ZapiszPartie();
    }

    void ZapiszPartie(){
        if(baza==null||partia.Count==0)return;
        try{
            baza.Wykonaj("BEGIN IMMEDIATE");
            foreach(var wpis in partia){
                baza.Wykonaj("INSERT OR IGNORE INTO hashe(sciezka,rozmiar,zmiana) VALUES(?,?,?)",wpis.Sciezka,wpis.Rozmiar,wpis.Zmiana);
                string kolumna=wpis.Pelny?"sha256":"probka";
                string druga=wpis.Pelny?"probka":"sha256";
                baza.Wykonaj("UPDATE hashe SET "+kolumna+"=?,"+druga+"=CASE WHEN wolumin=? THEN "+druga+" END,wolumin=? WHERE sciezka=? AND rozmiar=? AND zmiana=?",wpis.Skrot,wpis.Wolumin,wpis.Wolumin,wpis.Sciezka,wpis.Rozmiar,wpis.Zmiana);
            }
            baza.Wykonaj("COMMIT");
            partia.Clear();
        }catch(InvalidOperationException){Zamknij();}
    }

    void Zamknij(){
        if(baza!=null)baza.Dispose();
        baza=null;
        partia.Clear();
    }

    public void Dispose(){ZapiszPartie();Zamknij();}
    internal static long RozmiarWPamieci(){return Baza.RozmiarWPamieci(HasheWPamieci);}
    internal static void ZwolnijPamiec(){Baza.Zwolnij(HasheWPamieci);}
}
}
