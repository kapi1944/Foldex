using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Foldex {
// Message jest zrozumiały dla użytkownika, Szczegoly trafia pod „Więcej szczegółów”.
internal sealed class OdmowaSkanu : IOException {
    internal readonly string Szczegoly;
    internal OdmowaSkanu(string opis,string szczegoly,Exception przyczyna=null):base(opis,przyczyna){Szczegoly=szczegoly;}
}

// Filtr dotyczy wyników bieżącego profilu. Dane pominiętych folderów pozostają w głównym indeksie.
internal sealed class ZakresSkanu {
    static volatile ZakresSkanu aktywny;
    readonly string indeks=Program.Indeks;
    readonly List<string> pominiete;
    readonly List<string> wybrane;
    readonly string[] odlaczone;
    internal ZakresSkanu(){
        var ustawienia=Kafelki.Ustawienia;
        odlaczone=Nosniki.Odlaczone;
        pominiete=Skaner.Wykluczenia(ustawienia.WykluczeniaSkanu);
        if(ustawienia.UkryjOdlaczone)pominiete.AddRange(odlaczone);
        wybrane=ustawienia.TylkoZaznaczone?Uporzadkuj(ustawienia.ZakresySkanu):new List<string>();
    }
    internal static List<string> Uporzadkuj(IEnumerable<string> zakresy){
        var wynik=new List<string>();
        foreach(string adres in (zakresy??new string[0]).Select(s=>{
            if(String.IsNullOrWhiteSpace(s)||!System.Text.RegularExpressions.Regex.IsMatch(s,@"^[a-zA-Z]:\\"))throw new IOException("Wybierz pełną ścieżkę lokalną.");
            string pelna=Path.GetFullPath(s);
            return pelna.Length>3?pelna.TrimEnd('\\'):pelna;
        }).OrderBy(s=>s.Length)){
            if(!wynik.Any(w=>Skaner.WZakresie(adres,w)))wynik.Add(adres);
        }
        return wynik;
    }
    // SQLite nie przyjmuje parametrów definicji widoku. Każda ścieżka przechodzi przez wbudowane quote().
    internal static string WSciezkach(Baza baza,IEnumerable<string> sciezki,string pole){
        var warunki=new List<string>();
        foreach(string s in sciezki){
            var tekst=baza.Zapytaj("SELECT quote(?),quote(?),quote(?)",s,Program.ZakresOd(s),Program.ZakresDo(s))[0];
            warunki.Add("("+pole+"="+tekst[0]+" COLLATE NOCASE OR ("+pole+">"+tekst[1]+" COLLATE NOCASE AND "+pole+"<"+tekst[2]+" COLLATE NOCASE))");
        }
        return warunki.Count==0?"0":"("+String.Join(" OR ",warunki)+")";
    }
    internal string Widoczne(Baza baza,string pole){
        string warunek=pominiete.Count==0?"1":"NOT "+WSciezkach(baza,pominiete,pole);
        if(wybrane.Count>0)warunek+=" AND "+WSciezkach(baza,wybrane,pole);
        return warunek;
    }
    internal string Dostepne(Baza baza,string pole){return odlaczone.Length==0?"1":"NOT "+WSciezkach(baza,odlaczone,pole);}
    internal string Klucz {get{return Program.Json.Serialize(new {pominiete,wybrane,odlaczone});}}
    internal void Ustaw(){aktywny=this;}
    internal static void Zastosuj(Baza baza,string sciezka){
        var filtr=aktywny;
        if(filtr==null||sciezka!=filtr.indeks||sciezka!=Program.Indeks||(filtr.pominiete.Count==0&&filtr.wybrane.Count==0))return;
        baza.Wykonaj("CREATE TEMP VIEW pliki AS SELECT * FROM main.pliki WHERE "+filtr.Widoczne(baza,"sciezka"));
        string pola=String.Join(",",Sumy.Select(p=>"f."+p+"-COALESCE(k."+p+",0) AS "+p));
        baza.Wykonaj("CREATE TEMP VIEW widok_folderow AS SELECT f.sciezka,f.rodzic,f.nazwa,"+pola+",f.zmiana,f.duplikaty,f.sygnal,f.systemowy,f.uwagi,f.ostatni_skan FROM main.widok_folderow f LEFT JOIN main.korekty_folderow k ON k.sciezka=f.sciezka WHERE "+filtr.Widoczne(baza,"f.sciezka"));
    }
    static readonly string[] Sumy={"rozmiar","pliki","podfoldery","filmy","zdjecia","dokumenty","archiwa","inne"};
    internal void Zapisz(Baza baza){
        baza.Wykonaj("CREATE TABLE IF NOT EXISTS filtr_indeksu(klucz TEXT)");
        baza.Wykonaj("DELETE FROM filtr_indeksu");
        baza.Wykonaj("INSERT INTO filtr_indeksu VALUES(?)",Klucz);
        baza.Wykonaj("CREATE TABLE IF NOT EXISTS korekty_folderow(sciezka TEXT COLLATE NOCASE PRIMARY KEY,"+String.Join(",",Sumy)+")");
        baza.Wykonaj("DELETE FROM korekty_folderow");
        // Wystarczy odjąć sumy z korzeni wykluczeń od ich przodków. Nie przeliczamy wszystkich plików.
        var korekty=new Dictionary<string,long[]>(StringComparer.OrdinalIgnoreCase);
        foreach(string sciezka in Uporzadkuj(pominiete)){
            var wynik=baza.Zapytaj("SELECT "+String.Join(",",Sumy)+" FROM widok_folderow WHERE sciezka=? AND rozmiar>=0",sciezka);
            if(wynik.Count==0)continue;
            for(string rodzic=Path.GetDirectoryName(sciezka);rodzic!=null;rodzic=Path.GetDirectoryName(rodzic)){
                long[] sumy;
                if(!korekty.TryGetValue(rodzic,out sumy))korekty[rodzic]=sumy=new long[Sumy.Length];
                for(int i=0;i<sumy.Length;i++)sumy[i]+=Convert.ToInt64(wynik[0][i]);
                sumy[2]++;
            }
        }
        foreach(var para in korekty)baza.Wykonaj("INSERT INTO korekty_folderow VALUES(?,?,?,?,?,?,?,?,?)",new object[]{para.Key}.Concat(para.Value.Cast<object>()).ToArray());
    }
}

public static partial class Skaner {
    public static void PrzywrocWyniki(){OdswiezWyniki(CancellationToken.None,false);}
    public static void OdswiezWyniki(CancellationToken token){OdswiezWyniki(token,true);}
    static void OdswiezWyniki(CancellationToken token,bool wymus){
        using(var baza=new Baza(Program.Indeks,true)){
            // Sprawdź schemat przed pierwszą zmianą starej bazy.
            baza.Zapytaj("SELECT p.id,p.urzadzenie,f.ostatni_skan,g.potencjal,l.grupa FROM pliki p,widok_folderow f,grupy_duplikatow g,lokalizacje_duplikatow l LIMIT 0");
            Nosniki.Wczytaj(baza);
            var filtr=new ZakresSkanu();
            baza.Wykonaj("CREATE TABLE IF NOT EXISTS filtr_indeksu(klucz TEXT)");
            if(!wymus&&filtr.Klucz==Convert.ToString(baza.Wartosc("SELECT klucz FROM filtr_indeksu LIMIT 1"))){filtr.Ustaw();return;}
            baza.Wykonaj("BEGIN IMMEDIATE");
            try{
                baza.UstawAnulowanie(token);
                OdbudujDuplikaty(baza,filtr);
                OdbudujOznaczeniaDuplikatow(baza);
                baza.UstawAnulowanie(CancellationToken.None);
                token.ThrowIfCancellationRequested();
                baza.Wykonaj("COMMIT");
                filtr.Ustaw();
            }catch{baza.UstawAnulowanie(CancellationToken.None);baza.Wykonaj("ROLLBACK");throw;}
        }
    }

    // Wynik to prosty opis dla użytkownika; dane techniczne trafiają do „szczegoly”.
    public static string SkanujWspolnie(List<string> zakresy,bool hashe,CancellationToken token,Action<string> postep,List<string> szczegoly=null){
        var wybrane=ZakresSkanu.Uporzadkuj(zakresy);
        if(wybrane.Count==0)throw new IOException("Zaznacz dyski lub foldery.");
        var gotowe=new List<string>();
        var komunikaty=new List<string>();
        bool przelicz=false;
        try{
            for(int i=0;i<wybrane.Count;i++){
                token.ThrowIfCancellationRequested();
                string adres=wybrane[i];
                bool ostatni=i==wybrane.Count-1;
                postep((i+1)+" z "+wybrane.Count+" • "+adres);
                try{
                    string opis=Skanuj(adres,hashe,token,postep,gotowe,ostatni,prosty=>komunikaty.Add(prosty));
                    if(szczegoly!=null)szczegoly.Add(opis);
                    gotowe.Add(adres);
                    przelicz=!ostatni;
                }catch(OperationCanceledException){throw;}
                catch(Exception blad){
                    var odmowa=blad as OdmowaSkanu;
                    komunikaty.Add(adres+" • "+(odmowa!=null?odmowa.Message:"Nie udało się przeskanować tej lokalizacji. Poprzednie wyniki zostały zachowane."));
                    if(szczegoly!=null)szczegoly.Add(adres+" • "+(odmowa!=null?odmowa.Szczegoly:blad.Message));
                }
            }
        }finally{
            // W razie przerwania zachowujemy zatwierdzone zakresy, z aktualnymi licznikami.
            if(przelicz)OdswiezWyniki(CancellationToken.None);
        }
        if(gotowe.Count==0)throw new OdmowaSkanu(String.Join(Environment.NewLine,komunikaty),szczegoly==null?"":String.Join(Environment.NewLine,szczegoly));
        return String.Join(Environment.NewLine,komunikaty);
    }
}
}
