using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

namespace Foldex {
// Raport CSV grup duplikatów ze wskazaniem kopii do zostawienia. Tylko odczyt indeksu; niczego nie usuwa.
internal static class RaportDuplikatow {
    internal const string Zostaw="ZOSTAW",Nadmiarowa="NADMIAROWA",TenSamPlik="TEN SAM PLIK",Sprawdz="SPRAWDŹ";
    static readonly HashSet<string> FolderyTymczasowe=new HashSet<string>(new[]{"downloads","pobrane","temp","tmp","cache"},StringComparer.OrdinalIgnoreCase);

    sealed class Kopia {
        public string Sciezka,Tozsamosc,Zalecenie,Powod;
        public double Zmiana;
        public bool Odlaczona,Nieaktualna,Systemowa,Tymczasowa,ZNazwyKopia;
    }

    static bool NazwaKopii(string sciezka){
        string nazwa=Path.GetFileNameWithoutExtension(sciezka);
        return System.Text.RegularExpressions.Regex.IsMatch(nazwa,@"( - kopia| — kopia| - copy)( \(\d+\))?$| \(\d+\)$",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    static void Ocen(List<Kopia> kopie){
        // Kolejność kryteriów: poza folderami systemowymi i tymczasowymi, bez dopisku kopii, starsza, krótsza ścieżka.
        var kandydaci=kopie.Where(k=>!k.Odlaczona&&!k.Nieaktualna&&k.Tozsamosc!=null)
            .OrderByDescending(k=>k.Systemowa).ThenBy(k=>k.Tymczasowa).ThenBy(k=>k.ZNazwyKopia).ThenBy(k=>k.Zmiana)
            .ThenBy(k=>k.Sciezka.Length).ThenBy(k=>k.Sciezka,StringComparer.OrdinalIgnoreCase).ToList();
        var zostaje=kandydaci.FirstOrDefault();
        foreach(var k in kopie){
            if(k.Odlaczona){k.Zalecenie=Sprawdz;k.Powod="Nośnik odłączony";}
            else if(k.Nieaktualna){k.Zalecenie=Sprawdz;k.Powod="Plik zmienił się lub zniknął od skanu";}
            else if(k.Tozsamosc==null){k.Zalecenie=Sprawdz;k.Powod="Niepotwierdzona tożsamość pliku";}
            else if(k==zostaje){k.Zalecenie=Zostaw;k.Powod=PowodZostawienia(k,kandydaci);}
            else if(k.Tozsamosc==zostaje.Tozsamosc){k.Zalecenie=TenSamPlik;k.Powod="Dowiązanie do kopii do zostawienia; usunięcie nie zwalnia miejsca";}
            else if(k.Systemowa){k.Zalecenie=Sprawdz;k.Powod="Folder systemowy lub programu";}
            else {k.Zalecenie=Nadmiarowa;k.Powod="Identyczna zawartość jak kopia do zostawienia";}
        }
    }

    static string PowodZostawienia(Kopia wybrana,List<Kopia> kandydaci){
        if(kandydaci.Count==1)return "Jedyna dostępna i potwierdzona kopia";
        var inne=kandydaci.Skip(1).ToList();
        if(wybrana.Systemowa&&inne.Any(k=>!k.Systemowa))return "Folder systemowy lub programu";
        if(!wybrana.Tymczasowa&&inne.All(k=>k.Tymczasowa))return "Poza folderem tymczasowym i pobranymi";
        if(!wybrana.ZNazwyKopia&&inne.All(k=>k.ZNazwyKopia))return "Nazwa bez dopisku kopii";
        if(inne.All(k=>k.Zmiana>wybrana.Zmiana))return "Najstarsza data modyfikacji";
        return "Najlepsza według folderu, nazwy, daty i długości ścieżki";
    }

    static string Pole(string tekst){return "\""+(tekst??"").Replace("\"","\"\"")+"\"";}

    static bool Aktualna(Kopia kopia,long rozmiar){
        try{var plik=new FileInfo(kopia.Sciezka);return plik.Exists&&plik.Length==rozmiar&&Math.Abs((plik.LastWriteTimeUtc-Program.Epoka).TotalSeconds-kopia.Zmiana)<=0.001;}
        catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
    }

    // Filtr jest ten sam co na liście duplikatów: fragment ścieżki lub SHA-256.
    internal static int Zapisz(Baza baza,string filtr,TextWriter cel){
        string zapytanie="SELECT g.id,g.sha256,g.rozmiar,l.sciezka,p.zmiana,p.urzadzenie,p.tozsamosc FROM grupy_duplikatow g "+
            "JOIN lokalizacje_duplikatow l ON l.grupa=g.id JOIN pliki p ON p.sciezka=l.sciezka";
        var parametry=new List<object>();
        if(!String.IsNullOrEmpty(filtr)){
            zapytanie+=" WHERE g.sha256 LIKE ? ESCAPE '^' OR EXISTS(SELECT 1 FROM lokalizacje_duplikatow f WHERE f.grupa=g.id AND f.sciezka LIKE ? ESCAPE '^')";
            string wzorzec=OknoGlowne.WzorzecFiltra(filtr);
            parametry.Add(wzorzec);parametry.Add(wzorzec);
        }
        var wiersze=baza.Zapytaj(zapytanie+" ORDER BY g.potencjal DESC,g.id,l.sciezka",parametry.ToArray());
        cel.Write("Grupa;Zalecenie;Powód;Rozmiar (B);Zmodyfikowano;Ścieżka;SHA-256\r\n");
        int numer=0;
        for(int od=0;od<wiersze.Count;){
            long grupa=Convert.ToInt64(wiersze[od][0]);
            var kopie=new List<Kopia>();
            int doKonca=od;
            for(;doKonca<wiersze.Count&&Convert.ToInt64(wiersze[doKonca][0])==grupa;doKonca++){
                var r=wiersze[doKonca];
                string sciezka=(string)r[3],urzadzenie=Convert.ToString(r[5]),tozsamosc=Convert.ToString(r[6]);
                bool pewna=urzadzenie!=""&&urzadzenie!="0"&&tozsamosc!=""&&tozsamosc!="0";
                kopie.Add(new Kopia {Sciezka=sciezka,Zmiana=Convert.ToDouble(r[4]),Tozsamosc=pewna?urzadzenie+":"+tozsamosc:null,
                    Odlaczona=Nosniki.Odlaczony(sciezka),Systemowa=Skaner.CzySystemowy(sciezka),
                    Tymczasowa=sciezka.Split('\\').Any(c=>FolderyTymczasowe.Contains(c)),ZNazwyKopia=NazwaKopii(sciezka)});
            }
            // Indeks może być starszy niż dysk: kopii, której już nie ma, nie wolno wskazać do zostawienia.
            long dlugosc=Convert.ToInt64(wiersze[od][2]);
            foreach(var k in kopie)if(!k.Odlaczona)k.Nieaktualna=!Aktualna(k,dlugosc);
            Ocen(kopie);
            numer++;
            long rozmiar=Convert.ToInt64(wiersze[od][2]);
            foreach(var k in kopie.OrderBy(k=>k.Zalecenie!=Zostaw))
                cel.Write(String.Join(";",new[]{numer.ToString(CultureInfo.InvariantCulture),k.Zalecenie,Pole(k.Powod),rozmiar.ToString(CultureInfo.InvariantCulture),
                    Program.Data(k.Zmiana),Pole(k.Sciezka),(string)wiersze[od][1]})+"\r\n");
            od=doKonca;
        }
        return numer;
    }
}

public sealed partial class OknoGlowne {
    async void EksportujDuplikaty(){
        var dialog=new Microsoft.Win32.SaveFileDialog {Filter="CSV (rozdzielany średnikami)|*.csv",FileName="duplikaty-"+DateTime.Now.ToString("yyyy-MM-dd")+".csv"};
        if(dialog.ShowDialog(Okno)!=true)return;
        string plik=dialog.FileName,filtr=aktywnyFiltr,indeks=Program.Indeks;
        var przycisk=Kontrolka<System.Windows.Controls.Button>("RaportDuplikatowCsv");
        przycisk.IsEnabled=false;stan.Text="Zapisywanie raportu duplikatów…";
        try{
            int grupy=await Task.Run(()=>{
                using(var baza=new Baza(indeks,false))using(var cel=new StreamWriter(plik,false,new UTF8Encoding(true)))
                    return RaportDuplikatow.Zapisz(baza,filtr,cel);
            });
            stan.Text="Zapisano raport: grup "+grupy+" • "+plik;
        }catch(Exception blad){stan.Text="Nie zapisano raportu.";MessageBox.Show(Okno,blad.Message,"Raport duplikatów");}
        finally{przycisk.IsEnabled=true;}
    }
}
}
