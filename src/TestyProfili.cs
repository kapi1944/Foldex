using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Automation;

namespace Foldex {
internal static class TestyProfili {
    internal static void Uruchom(string katalog,List<string> wyniki){
        var poprzednie=Kafelki.Ustawienia;
        var poprzedniKatalog=Program.Katalog;
        try{
            Program.Katalog=Directory.CreateDirectory(Path.Combine(katalog,"profile-skanowania")).FullName;
            File.WriteAllText(Path.Combine(Program.Katalog,"wyglad.json"),@"{""WykluczeniaSkanu"":[""D:\\Archiwum""],""SkalaDuzych"":110}");
            Kafelki.Wczytaj();
            var u=Kafelki.Ustawienia;
            TestyOperacji.Wymagaj(!u.OdswiezPrzyStarcie&&!u.TylkoZaznaczone&&!u.UkryjOdlaczone&&u.SkalaDuzych==110&&u.WykluczeniaSkanu.Single()==@"D:\Archiwum","Zachowanie wyjątków i wyglądu starszej wersji, domyślnie odświeżanie ręczne");
            var profil=new ProfilSkanowania {Nazwa=" Wszystkie dyski ",Zakresy={@"C:\",@"D:\",@"M:\",@"d:\",@"D:\Filmy"},Wykluczenia={@"C:\Program Files",@"C:\Users\Test\Documents"}};
            profil.ZapiszProfil(u,null);
            TestyOperacji.Wymagaj(profil.Zakresy.Count==3&&u.WykluczeniaSkanu.Single()==@"D:\Archiwum","Usunięcie powtórzeń i zagnieżdżeń, zapis profilu bez zastosowania");
            u.ProfilStartowy=profil.Nazwa;u.OdswiezPrzyStarcie=true;
            var zmieniony=new ProfilSkanowania {Nazwa="Wspólny",Zakresy=profil.Zakresy,Wykluczenia=profil.Wykluczenia};
            zmieniony.ZapiszProfil(u,profil);
            var reczny=new ProfilSkanowania {Nazwa="Multimedia",Zakresy={@"D:\Filmy",@"M:\Zdjęcia"},Wykluczenia={@"D:\Filmy\Surowe"},TylkoZaznaczone=true,UkryjOdlaczone=true,PelneHashe=false};
            reczny.ZapiszProfil(u,null);reczny.Zastosuj(u,true);
            Kafelki.Zapisz();Kafelki.Wczytaj();u=Kafelki.Ustawienia;
            var start=ProfilSkanowania.Startowy(u);
            TestyOperacji.Wymagaj(u.ProfileSkanowania.Count==2&&start!=null&&start.Nazwa=="Wspólny"&&start.Wykluczenia.Count==2,"Zmiana nazwy zachowuje profil startowy po ponownym wczytaniu");
            TestyOperacji.Wymagaj(u.TylkoZaznaczone&&u.UkryjOdlaczone&&u.ZakresySkanu.SequenceEqual(reczny.Zakresy)&&u.WykluczeniaSkanu.SequenceEqual(reczny.Wykluczenia),"Ostatni wybór i własne wyjątki");
            start.Zastosuj(u,false);
            TestyOperacji.Wymagaj(!u.TylkoZaznaczone&&!u.UkryjOdlaczone&&u.ZakresySkanu.Count==3&&!u.OstatniSkan.PelneHashe&&u.OstatniSkan.Zakresy.Count==2,"Profil startowy nie zmienia ostatniego ręcznego wyboru");
            foreach(var bledny in new[]{
                new ProfilSkanowania {Nazwa="wspólny",Zakresy={@"D:\"}},
                new ProfilSkanowania {Nazwa="  ",Zakresy={@"C:\"}},
                new ProfilSkanowania {Nazwa="Pusty"},
                new ProfilSkanowania {Nazwa="Konflikt",Zakresy={@"D:\Zdjęcia\Pliki"},Wykluczenia={@"D:\Zdjęcia"}},
                new ProfilSkanowania {Nazwa="Względna",Zakresy={@"..\Zdjęcia"}},
                new ProfilSkanowania {Nazwa="Korzeń",Zakresy={@"M:\"},Wykluczenia={@"M:\"}}
            }){
                bool odrzucono=false;
                try{bledny.ZapiszProfil(u,null);}catch(ArgumentException){odrzucono=true;}
                TestyOperacji.Wymagaj(odrzucono&&u.ProfileSkanowania.Count==2,"Odrzucenie błędnego profilu "+bledny.Nazwa);
            }
            start.UsunProfil(u);Kafelki.Zapisz();Kafelki.Wczytaj();u=Kafelki.Ustawienia;
            TestyOperacji.Wymagaj(!u.OdswiezPrzyStarcie&&ProfilSkanowania.Startowy(u)==null&&u.ProfileSkanowania.Single().Nazwa==reczny.Nazwa&&u.ZakresySkanu.Count==3,"Usunięcie profilu wyłącza jego start i zachowuje aktywne wyniki");
            wyniki.Add("Profile skanowania, migracja wyjątków, walidacja ścieżek, ustawienia po restarcie i niezależny profil startowy: OK");
        }finally{Program.Katalog=poprzedniKatalog;Kafelki.Ustawienia=poprzednie;}
    }
}

public sealed partial class OknoGlowne {
    void ZrzutyProfili(string katalog){
        var poprzednie=Kafelki.Ustawienia;
        var poprzedniStan=stan.Text;var poprzedniKomunikat=komunikatSkanu;
        var testowy=new ProfilSkanowania {Nazwa="Wszystkie dyski",Zakresy={@"C:\",@"D:\",@"M:\"},
            Wykluczenia={@"C:\Program Files",@"C:\Users\Test\Documents",@"M:\Archiwum\Kopie zapasowe\Zdjęcia robocze\Pliki tymczasowe\Miniatury"}};
        try{
            Kafelki.Ustawienia=new Wyglad {ProfileSkanowania={testowy},OstatniSkan=testowy};
            oknoSkanu=new EdytorSkanu(this,new[]{@"C:\",@"D:\",@"M:\"}) {Width=990,Height=756};
            Renderuj(oknoSkanu,Path.Combine(katalog,"61-profile-100.png"));
            var pola=Potomkowie(oknoSkanu).OfType<CheckBox>().Where(p=>p.Tag is string).ToArray();
            TestyOperacji.Wymagaj(pola.Length==6&&pola.All(p=>p.IsChecked==true&&p.IsTabStop),"Profil zawiera 3 dyski i 3 wyjątki dostępne z klawiatury");
            var przyciski=Potomkowie(oknoSkanu).OfType<Button>().ToList();
            var skanuj=przyciski.Single(p=>Convert.ToString(p.Content)=="Skanuj zaznaczone");
            var anuluj=przyciski.Single(p=>Convert.ToString(p.Content)=="Anuluj skan");
            TestyOperacji.Wymagaj(skanuj.IsEnabled&&skanuj.IsTabStop&&!anuluj.IsEnabled,"Przed skanem aktywne uruchomienie");
            ((FrameworkElement)((Grid)oknoSkanu.Content).Children[0]).LayoutTransform=new ScaleTransform(1.5,1.5);
            oknoSkanu.Width=1260;oknoSkanu.Height=858;
            zajety=true;anulowanie=new CancellationTokenSource();
            StanSkanu(@"2 z 3 • D:\ • Potwierdzanie duplikatów");
            Renderuj(oknoSkanu,Path.Combine(katalog,"62-profile-150.png"));
            TestyOperacji.Wymagaj(!skanuj.IsEnabled&&anuluj.IsEnabled&&anuluj.IsTabStop&&anuluj.IsVisible,"Podczas skanu widoczne anulowanie dostępne z klawiatury");
            anuluj.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestyOperacji.Wymagaj(anulowanie.IsCancellationRequested&&!anuluj.IsEnabled,"Anulowanie przekazuje żądanie tylko raz");
            anulowanie.Dispose();anulowanie=null;zajety=false;
            StanSkanu(@"W:\ • To dysk sieciowy (udostępniony folder).",@"W:\ • Nie można rozpoznać nośnika.");
            var wiecej=Potomkowie(oknoSkanu).OfType<Expander>().Single();
            TestyOperacji.Wymagaj(wiecej.Visibility==Visibility.Visible&&!wiecej.IsExpanded,"Szczegóły skanu zwinięte i dostępne");
            wiecej.IsExpanded=true;
            Renderuj(oknoSkanu,Path.Combine(katalog,"63-profile-szczegoly.png"));
            StanSkanu("Zapisano.");
            TestyOperacji.Wymagaj(wiecej.Visibility==Visibility.Collapsed,"Bez szczegółów rozwijanie ukryte");
            oknoSkanu.Close();

            // Skróty testujemy wyłącznie na katalogu tej próby, bez wybierania rzeczywistych dysków.
            string adres=Directory.CreateDirectory(Path.Combine(katalog,"proba-skrotow")).FullName;
            Kafelki.Ustawienia=new Wyglad {OstatniSkan=new ProfilSkanowania {Zakresy={adres}}};
            oknoSkanu=new EdytorSkanu(this,new string[0]);
            oknoSkanu.Show();oknoSkanu.UpdateLayout();
            var nazwa=Potomkowie(oknoSkanu).OfType<TextBox>().Single(p=>AutomationProperties.GetName(p)=="Nazwa profilu");
            nazwa.Text="Próba klawiatury";
            TestyOperacji.Wymagaj(oknoSkanu.ObsluzKlawisz(Key.S,ModifierKeys.Control)&&
                Kafelki.Ustawienia.ProfileSkanowania.Single().Zakresy.SequenceEqual(new[]{adres}),"Ctrl+S zapisuje zaznaczony zakres");
            TestyOperacji.Wymagaj(oknoSkanu.ObsluzKlawisz(Key.Enter,ModifierKeys.Control)&&zajety,"Ctrl+Enter uruchamia skan");
            TestyOperacji.Wymagaj(oknoSkanu.ObsluzKlawisz(Key.Escape,ModifierKeys.None)&&anulowanie.IsCancellationRequested,"Escape anuluje skan");
            Oczekuj(()=>!zajety&&wczytanaWersja==wersja);
        }finally{
            if(anulowanie!=null)anulowanie.Dispose();anulowanie=null;zajety=false;
            if(oknoSkanu!=null)oknoSkanu.Close();oknoSkanu=null;
            Kafelki.Ustawienia=poprzednie;stan.Text=poprzedniStan;komunikatSkanu=poprzedniKomunikat;
        }
    }
}
}
