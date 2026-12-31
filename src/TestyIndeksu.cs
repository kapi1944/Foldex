using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Foldex {
static class TestyIndeksu {
    static void Wymagaj(bool warunek,string opis){
        if(!warunek)throw new InvalidOperationException("TEST INDEKSU: "+opis);
    }

    static void SprawdzWidok(int pliki,int grupy,int zapisane){
        using(var baza=new Baza(Program.Indeks,false)){
            Wymagaj(Convert.ToInt32(baza.Wartosc("SELECT count(*) FROM pliki"))==pliki,"Liczba widocznych plików: "+pliki);
            Wymagaj(Convert.ToInt32(baza.Wartosc("SELECT count(*) FROM grupy_duplikatow"))==grupy,"Liczba grup: "+grupy);
            Wymagaj(Convert.ToInt32(baza.Wartosc("SELECT count(*) FROM main.pliki"))==zapisane,"Zachowanie pełnego indeksu");
        }
    }

    static void SprawdzOdmowe(Wiersz element,string opis){
        try{Nosniki.SprawdzElement(element);}
        catch(IOException){return;}
        throw new InvalidOperationException("TEST INDEKSU: "+opis);
    }

    // Udział sieciowy i alias z subst nie mają identyfikatora woluminu. Alias pokazuje ten sam folder bez tworzenia udziału.
    static string UtworzAlias(string folder){
        for(char litera='Z';litera>'C';litera--){
            if(Array.Exists(DriveInfo.GetDrives(),d=>d.Name[0]==litera))continue;
            if(Subst(litera+": \""+folder+"\"")==0)return litera+":\\";
        }
        throw new InvalidOperationException("TEST INDEKSU: brak wolnej litery na alias");
    }
    static int Subst(string argumenty){
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"subst.exe"),argumenty){UseShellExecute=false,CreateNoWindow=true};
        using(var proces=Process.Start(start)){proces.WaitForExit();return proces.ExitCode;}
    }

    static void SprawdzAlias(string proba){
        string zrodlo=Path.Combine(proba,"udostepniony");
        Directory.CreateDirectory(zrodlo);
        File.WriteAllBytes(Path.Combine(zrodlo,"a.bin"),new byte[41]);
        File.WriteAllBytes(Path.Combine(zrodlo,"b.bin"),new byte[41]);
        Program.Indeks=Program.PlikIndeksu=Path.Combine(Program.Katalog,"dane","alias.sqlite");
        Baza.UtworzPustyIndeks(Program.Indeks);
        Kafelki.Ustawienia=new Wyglad();
        string alias=UtworzAlias(zrodlo);
        try{
            var szczegoly=new List<string>();
            string komunikat=Skaner.SkanujWspolnie(new List<string>{zrodlo,alias},true,CancellationToken.None,s=>{},szczegoly);
            Wymagaj(komunikat.Contains(alias+" • Foldex nie rozpoznał tego dysku.")&&komunikat.Contains(zrodlo+" • Gotowe."),"Prosty opis odmowy i udanego skanu");
            Wymagaj(szczegoly.Exists(s=>s.StartsWith(alias+" • Nie można rozpoznać nośnika:",StringComparison.Ordinal)),"Odmowa skanu litery bez identyfikatora woluminu");
            SprawdzWidok(2,1,2);
            // F5 dopisuje pliki aliasu do indeksu bez skrótów; nie mogą stać się kopiami.
            OperacjePlikowe.OdswiezFolder(alias);
            Skaner.SkanujWspolnie(new List<string>{zrodlo},true,CancellationToken.None,s=>{});
            SprawdzWidok(4,1,4);
            using(var baza=new Baza(Program.Indeks,false)){
                Wymagaj(Convert.ToInt32(baza.Wartosc("SELECT lokalizacje FROM grupy_duplikatow"))==2,"Alias nie tworzy fałszywych kopii");
                Wymagaj(Convert.ToInt32(baza.Wartosc("SELECT potencjal FROM grupy_duplikatow"))==41,"Alias nie zawyża miejsca do odzyskania");
            }
        }finally{Subst(alias.Substring(0,2)+" /D");}
    }

    static void SprawdzRaport(string proba){
        string zakres=Path.Combine(proba,"raport"),glowny=Path.Combine(zakres,"zdjecia"),pobrane=Path.Combine(zakres,"Pobrane");
        Directory.CreateDirectory(glowny);Directory.CreateDirectory(pobrane);
        string oryginal=Path.Combine(glowny,"foto.bin"),kopia=Path.Combine(glowny,"foto - kopia.bin"),sciagniete=Path.Combine(pobrane,"a.bin");
        foreach(string plik in new[]{oryginal,kopia,sciagniete}){
            File.WriteAllBytes(plik,new byte[57]);
            File.SetLastWriteTimeUtc(plik,new DateTime(2025,1,plik==oryginal?3:1,0,0,0,DateTimeKind.Utc));
        }
        Program.Indeks=Program.PlikIndeksu=Path.Combine(Program.Katalog,"dane","raport.sqlite");
        Baza.UtworzPustyIndeks(Program.Indeks);
        Kafelki.Ustawienia=new Wyglad();
        Skaner.SkanujWspolnie(new List<string>{zakres},true,CancellationToken.None,s=>{});
        Func<string,string> raport=filtr=>{
            using(var baza=new Baza(Program.Indeks,false))using(var cel=new StringWriter()){RaportDuplikatow.Zapisz(baza,filtr,cel);return cel.ToString();}
        };
        Func<string,string,string,bool> ma=(tekst,sciezka,zalecenie)=>Array.Exists(tekst.Split('\n'),w=>w.Contains("\""+sciezka+"\"")&&w.StartsWith("1;"+zalecenie+";",StringComparison.Ordinal));
        string wynik=raport("");
        Wymagaj(ma(wynik,oryginal,"ZOSTAW")&&ma(wynik,kopia,"NADMIAROWA")&&ma(wynik,sciagniete,"NADMIAROWA"),"Zostaje plik poza Pobranymi i bez dopisku kopii, nawet gdy jest młodszy");
        Wymagaj(raport("foto")==wynik&&!raport("brak-takiej-nazwy").Contains(oryginal),"Raport stosuje filtr listy");
        File.Delete(oryginal);
        wynik=raport("");
        Wymagaj(ma(wynik,oryginal,"SPRAWDŹ")&&ma(wynik,kopia,"ZOSTAW")&&ma(wynik,sciagniete,"NADMIAROWA"),"Brakujący plik nie jest wskazany do zostawienia");
    }

    // Zakres w ścieżce z nazwą systemową (profil w AppData) jest skanowany, a taka nazwa podfolderu wewnątrz zakresu nadal jest pomijana.
    static void SprawdzZakresPodAppData(string proba){
        string zakres=Path.Combine(proba,"AppData","zakres");
        Directory.CreateDirectory(Path.Combine(zakres,"AppData"));
        File.WriteAllBytes(Path.Combine(zakres,"a.bin"),new byte[27]);
        File.WriteAllBytes(Path.Combine(zakres,"b.bin"),new byte[27]);
        File.WriteAllBytes(Path.Combine(zakres,"AppData","c.bin"),new byte[27]);
        Program.Indeks=Program.PlikIndeksu=Path.Combine(Program.Katalog,"dane","zakres-appdata.sqlite");
        Baza.UtworzPustyIndeks(Program.Indeks);
        Kafelki.Ustawienia=new Wyglad();
        Skaner.SkanujWspolnie(new List<string>{zakres},true,CancellationToken.None,s=>{});
        SprawdzWidok(2,1,2);
    }

    public static void Uruchom(string katalog,List<string> wyniki){
        string instalacja=Program.Katalog,indeks=Program.Indeks,plikIndeksu=Program.PlikIndeksu;
        bool pamiec=Program.BezPlikowRoboczych;
        var wyglad=Kafelki.Ustawienia;
        string proba=Path.Combine(katalog,"wspolny-indeks"),pierwszy=Path.Combine(proba,"A'"),drugi=Path.Combine(proba,"B'");
        string podfolder=Path.Combine(pierwszy,"Program Files"),wykluczony=Path.Combine(drugi,"Program Files");
        Directory.CreateDirectory(podfolder);Directory.CreateDirectory(wykluczony);
        string plik=Path.Combine(podfolder,"plik.bin");
        File.WriteAllBytes(plik,new byte[333]);
        File.Copy(plik,Path.Combine(wykluczony,"kopia.bin"));
        File.WriteAllBytes(Path.Combine(drugi,"inny.bin"),new byte[17]);
        try{
            Program.Katalog=Path.Combine(proba,"instalacja")+Path.DirectorySeparatorChar;
            Program.BezPlikowRoboczych=false;
            Program.Indeks=Program.PlikIndeksu=Path.Combine(Program.Katalog,"dane","indeks.sqlite");
            Baza.UtworzPustyIndeks(Program.Indeks);
            var ustawienia=Kafelki.Ustawienia=new Wyglad();
            var zakresy=new List<string>{pierwszy,drugi,podfolder,pierwszy};
            long skany=Skaner.LiczbaSkanow;
            Skaner.SkanujWspolnie(zakresy,true,CancellationToken.None,s=>{});
            Wymagaj(Skaner.LiczbaSkanow==skany+2,"Pomijanie powtórzonych i zagnieżdżonych zakresów");
            SprawdzWidok(3,1,3);
            using(var baza=new Baza(Program.Indeks,false)){
                Wymagaj(Convert.ToInt32(baza.Wartosc("SELECT potencjal FROM grupy_duplikatow"))==333,"Kopie z dwóch zakresów");
            }

            // Wykluczenie w profilu B nie kasuje wyników profilu A i nie obejmuje identycznej nazwy na innej ścieżce.
            ustawienia.WykluczeniaSkanu.Add(wykluczony);
            File.WriteAllBytes(Path.Combine(wykluczony,"nowy.bin"),new byte[21]);
            Skaner.SkanujWspolnie(zakresy,true,CancellationToken.None,s=>{});
            SprawdzWidok(2,0,3);
            using(var baza=new Baza(Program.Indeks,false)){
                Wymagaj(Convert.ToInt64(baza.Wartosc("SELECT rozmiar FROM widok_folderow WHERE sciezka=?",drugi))==17,"Suma folderu pomija wykluczoną kopię");
                Wymagaj(Convert.ToString(baza.Wartosc("SELECT sciezka FROM pliki WHERE rozmiar=333"))==plik,"Wyjątek dotyczy tylko podanej ścieżki");
            }
            skany=Skaner.LiczbaSkanow;
            long probki=Skaner.LiczbaProbek,hashe=Skaner.LiczbaHashowan;
            ustawienia.WykluczeniaSkanu.Clear();
            Skaner.OdswiezWyniki(CancellationToken.None);SprawdzWidok(3,1,3);
            ustawienia.TylkoZaznaczone=true;ustawienia.ZakresySkanu.Add(pierwszy);
            Skaner.OdswiezWyniki(CancellationToken.None);SprawdzWidok(1,0,3);
            ustawienia.TylkoZaznaczone=false;
            Skaner.OdswiezWyniki(CancellationToken.None);SprawdzWidok(3,1,3);
            Wymagaj(Skaner.LiczbaSkanow==skany&&Skaner.LiczbaProbek==probki&&Skaner.LiczbaHashowan==hashe,"Zmiana widoku bez skanu i skrótów");
            wyniki.Add("Wspólny skan, grupy między zakresami, profile A → B → A i filtr zaznaczenia: OK");

            File.WriteAllBytes(Path.Combine(pierwszy,"nowy.bin"),new byte[19]);
            bool przerwano=false;
            using(var anulowanie=new CancellationTokenSource()){
                try{
                    Skaner.SkanujWspolnie(zakresy,true,anulowanie.Token,tekst=>{
                        if(tekst.StartsWith(drugi+" • ",StringComparison.Ordinal))anulowanie.Cancel();
                    });
                }catch(OperationCanceledException){przerwano=true;}
            }
            Wymagaj(przerwano,"Anulowanie drugiego zakresu");
            SprawdzWidok(4,1,4);
            using(var baza=new Baza(Program.Indeks,false)){
                Wymagaj(Convert.ToInt32(baza.Wartosc("SELECT count(*) FROM pliki WHERE rozmiar=19"))==1,"Pierwszy zakres pozostał zatwierdzony");
                Wymagaj(Convert.ToInt32(baza.Wartosc("SELECT count(*) FROM pliki WHERE rozmiar=21"))==0,"Drugi zakres zachował poprzedni stan");
            }
            string brak=Path.Combine(proba,"X");
            string komunikat=Skaner.SkanujWspolnie(new List<string>{brak,drugi},true,CancellationToken.None,s=>{});
            Wymagaj(komunikat.Contains(brak),"Brakujący folder zgłoszony w podsumowaniu");
            SprawdzWidok(5,1,5);
            wyniki.Add("Anulowanie nieukończonego zakresu i dalszy skan mimo niedostępnego źródła: OK");

            var element=new Wiersz {Rodzaj="plik",Sciezka=plik,WIndeksie=true,Rozmiar=333,Zmiana=(File.GetLastWriteTimeUtc(plik)-Program.Epoka).TotalSeconds};
            Nosniki.SprawdzElement(element);
            using(var baza=new Baza(Program.Indeks,true))baza.Wykonaj("DROP TABLE skany");
            Skaner.PrzywrocWyniki();
            Wymagaj(!Nosniki.Odlaczony(plik)&&Nosniki.Opis(plik).Contains("Skan"),"Odczyt numeru nośnika i daty ze starszego indeksu");
            SprawdzWidok(5,1,5);
            using(var baza=new Baza(Program.Indeks,true))baza.Wykonaj("UPDATE skany SET wolumin='inny-nosnik'");
            Skaner.OdswiezWyniki(CancellationToken.None);
            Wymagaj(Nosniki.Odlaczony(plik)&&Nosniki.Opis(plik).Contains("Odłączony")&&Nosniki.Opis(plik).Contains("Skan"),"Opis i data odłączonego nośnika");
            SprawdzWidok(5,1,5);
            using(var baza=new Baza(Program.Indeks,false)){
                Wymagaj(Convert.ToInt32(baza.Wartosc("SELECT potencjal FROM grupy_duplikatow"))==0,"Odłączone pliki nie zawyżają odzysku");
            }
            SprawdzOdmowe(element,"Inny nośnik pod tą samą literą");
            ustawienia.UkryjOdlaczone=true;
            Skaner.OdswiezWyniki(CancellationToken.None);SprawdzWidok(0,0,5);
            using(var baza=new Baza(Program.Indeks,true))baza.Wykonaj("UPDATE skany SET wolumin=?",Nosniki.Id(plik));
            Skaner.OdswiezWyniki(CancellationToken.None);SprawdzWidok(5,1,5);
            Nosniki.SprawdzElement(element);
            using(var baza=new Baza(Program.Indeks,true))baza.Wykonaj("UPDATE pliki SET tozsamosc='inna' WHERE sciezka=?",plik);
            SprawdzOdmowe(element,"Inna tożsamość pliku o tym samym rozmiarze i dacie");
            wyniki.Add("Migracja indeksu, symulacja odłączenia, filtr, odzysk i kontrola tożsamości przed operacją: OK");

            long czas=File.GetLastWriteTimeUtc(plik).Ticks;
            using(var pamiecHashy=new PamiecHashy())pamiecHashy.Dodaj(plik,333,czas,true,"stary");
            using(var baza=new Baza(Path.Combine(Program.Katalog,"dane","hashe.sqlite"),true))
                baza.Wykonaj("UPDATE hashe SET wolumin='obcy' WHERE sciezka=?",plik);
            using(var pamiecHashy=new PamiecHashy()){
                Wymagaj(pamiecHashy.Pobierz(plik,333,czas,true)==null,"Odmowa pobrania skrótu z innego nośnika");
                pamiecHashy.Dodaj(plik,333,czas,false,"nowa");
            }
            using(var pamiecHashy=new PamiecHashy())
                Wymagaj(pamiecHashy.Pobierz(plik,333,czas,true)==null&&pamiecHashy.Pobierz(plik,333,czas,false)=="nowa","Nowa próbka nie przywraca obcego skrótu");

            string trzeci=Path.Combine(proba,"M"),inna=Path.Combine(trzeci,"kopia.bin");
            Directory.CreateDirectory(trzeci);File.WriteAllBytes(inna,new byte[19]);
            probki=Skaner.LiczbaProbek;
            Skaner.Skanuj(trzeci,true,CancellationToken.None,s=>{});
            Wymagaj(Skaner.LiczbaProbek==probki+1,"Brak odczytu starszego pliku z innego zakresu");
            using(var baza=new Baza(Program.Indeks,false)){
                var wpis=new Wiersz {Rodzaj="plik",Sciezka=inna,Rozmiar=19};
                OknoGlowne.UzupelnijKopie(baza,new[]{wpis});
                Wymagaj(wpis.Kopie==0&&wpis.Kandydaci==2&&wpis.StatusDuplikatu.Contains("Do potwierdzenia"),"Nieznana próbka w starszym zakresie");
            }
            var profil=new ProfilSkanowania {Nazwa="Wyjątek",Zakresy={pierwszy},Wykluczenia={podfolder}};
            profil.ZapiszProfil(ustawienia,null);profil.Zastosuj(ustawienia,true);
            string nowa=OperacjePlikowe.ZmienNazwe(pierwszy,"Nowa nazwa",true);
            Kafelki.Wczytaj();
            Wymagaj(Kafelki.Ustawienia.ProfileSkanowania[0].Zakresy[0]==nowa&&
                Kafelki.Ustawienia.OstatniSkan.Wykluczenia[0]==Path.Combine(nowa,"Program Files"),"Zmiana nazwy przenosi profil i wyjątek");
            Wymagaj(Nosniki.Opis(nowa).Contains("Skan"),"Data skanu po zmianie nazwy folderu");
            using(var baza=new Baza(Program.Indeks,false))
                Wymagaj(Convert.ToInt32(baza.Wartosc("SELECT count(*) FROM pliki WHERE rozmiar=333"))==1,"Wyjątek chroni nadal ten sam podfolder");
            wyniki.Add("Powiązanie pamięci skrótów z nośnikiem i niepotwierdzone kopie bez odczytu poza wyborem: OK");
            SprawdzAlias(proba);
            SprawdzZakresPodAppData(proba);
            wyniki.Add("Zakres w ścieżce z AppData skanowany, podfolder AppData w zakresie pominięty: OK");
            wyniki.Add("Litera bez identyfikatora woluminu (udział, alias) bez fałszywych duplikatów: OK");
            SprawdzRaport(proba);
            wyniki.Add("Raport duplikatów: kopia do zostawienia, filtr i brakujący plik: OK");
        }finally{
            Kafelki.Ustawienia=wyglad;
            Program.Katalog=instalacja;Program.Indeks=indeks;Program.PlikIndeksu=plikIndeksu;Program.BezPlikowRoboczych=pamiec;
            Skaner.PrzywrocWyniki();
        }
    }
}
}
