using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Foldex {
public sealed class ProfilSkanowania {
    public string Nazwa;
    public List<string> Zakresy=new List<string>(),Wykluczenia=new List<string>();
    public bool PelneHashe=true,TylkoZaznaczone,UkryjOdlaczone;

    // Profil może zawierać odłączony dysk. Dostępność sprawdzamy dopiero przy skanowaniu.
    internal static string Sciezka(string wpis,bool wykluczenie){
        string tekst=(wpis??"").Trim().Trim('"').Replace('/','\\');
        if(tekst.Length<3||!Char.IsLetter(tekst[0])||tekst[1]!=':'||tekst[2]!='\\'||
            tekst.IndexOfAny(new[]{'*','?',':'},2)>=0)
            throw new ArgumentException(@"Podaj pełną ścieżkę, np. D:\Filmy.");
        string pelna=Path.GetFullPath(tekst);
        if(pelna.Length>3)pelna=pelna.TrimEnd('\\');
        if(wykluczenie&&pelna.Length==3)throw new ArgumentException("Aby pominąć cały dysk, odznacz go na liście lokalizacji.");
        return pelna;
    }

    internal void Sprawdz(bool wymagajZakresu){
        if(Zakresy==null||Wykluczenia==null)throw new ArgumentException("Niepełne ustawienia profilu. Sprawdź listy folderów.");
        Zakresy=ZakresSkanu.Uporzadkuj(Zakresy.Select(s=>Sciezka(s,false)));
        Wykluczenia=ZakresSkanu.Uporzadkuj(Wykluczenia.Select(s=>Sciezka(s,true)));
        if((wymagajZakresu||TylkoZaznaczone)&&Zakresy.Count==0)
            throw new ArgumentException("Zaznacz co najmniej jeden dysk lub folder.");
        foreach(string zakres in Zakresy)
            if(Wykluczenia.Any(w=>Skaner.WZakresie(zakres,w)))
                throw new ArgumentException("Zaznaczona lokalizacja jest wykluczona. Odznacz ją lub usuń wyjątek. "+zakres);
    }

    internal static ProfilSkanowania Startowy(Wyglad ustawienia){
        if(!ustawienia.OdswiezPrzyStarcie||String.IsNullOrWhiteSpace(ustawienia.ProfilStartowy))return null;
        return ustawienia.ProfileSkanowania.FirstOrDefault(p=>String.Equals(p.Nazwa,ustawienia.ProfilStartowy,StringComparison.OrdinalIgnoreCase));
    }

    internal void ZapiszProfil(Wyglad ustawienia,ProfilSkanowania poprzedni){
        Sprawdz(true);
        Nazwa=(Nazwa??"").Trim();
        if(Nazwa.Length==0||Nazwa.Length>80||Nazwa.Any(Char.IsControl))throw new ArgumentException("Podaj nazwę profilu o długości do 80 znaków.");
        if(ustawienia.ProfileSkanowania.Any(p=>p!=poprzedni&&String.Equals(p.Nazwa,Nazwa,StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Profil o tej nazwie już istnieje. Wybierz inną nazwę.");
        if(poprzedni==null)ustawienia.ProfileSkanowania.Add(this);
        else{
            if(Startowy(ustawienia)==poprzedni)ustawienia.ProfilStartowy=Nazwa;
            ustawienia.ProfileSkanowania[ustawienia.ProfileSkanowania.IndexOf(poprzedni)]=this;
        }
    }

    internal void UsunProfil(Wyglad ustawienia){
        if(Startowy(ustawienia)==this){ustawienia.OdswiezPrzyStarcie=false;ustawienia.ProfilStartowy=null;}
        ustawienia.ProfileSkanowania.Remove(this);
    }

    internal void Zastosuj(Wyglad ustawienia,bool zapamietaj){
        ustawienia.ZakresySkanu=new List<string>(Zakresy);
        ustawienia.WykluczeniaSkanu=new List<string>(Wykluczenia);
        ustawienia.TylkoZaznaczone=TylkoZaznaczone;
        ustawienia.UkryjOdlaczone=UkryjOdlaczone;
        if(zapamietaj)ustawienia.OstatniSkan=this;
    }
}

public sealed partial class OknoGlowne {
    EdytorSkanu oknoSkanu;
    string komunikatSkanu,szczegolySkanu;
    bool uruchomionoProfil;

    void OknoSkanowania(){
        if(oknoSkanu!=null){oknoSkanu.WindowState=WindowState.Normal;oknoSkanu.Activate();return;}
        oknoSkanu=new EdytorSkanu(this);
        oknoSkanu.Closed+=(s,e)=>oknoSkanu=null;
        oknoSkanu.Show();
    }

    internal void UruchomProfilStartowy(){
        if(uruchomionoProfil||Program.TrybTestowy||zamykanie)return;
        uruchomionoProfil=true;
        var profil=ProfilSkanowania.Startowy(Kafelki.Ustawienia);
        if(profil!=null)WykonajSkan(profil,true,true);
    }

    void StanSkanu(string tekst,string szczegoly=null){
        komunikatSkanu=tekst;szczegolySkanu=szczegoly;
        if(oknoSkanu!=null)oknoSkanu.PokazStan(tekst,szczegoly);
        stan.Text=tekst.Split('\n')[0];
    }

    void PrzerwijSkan(){
        if(anulowanie==null||anulowanie.IsCancellationRequested)return;
        anulowanie.Cancel();
        StanSkanu("Anulowanie… Ukończone zakresy pozostaną w indeksie.");
    }

    async void WykonajSkan(ProfilSkanowania profil,bool skanuj,bool start){
        if(zajety||zamykanie)return;
        try{profil.Sprawdz(skanuj);}
        catch(Exception blad){StanSkanu(blad.Message);return;}
        var ustawienia=Kafelki.Ustawienia;
        profil.Zastosuj(ustawienia,!start);
        string ostrzezenie="";
        try{Kafelki.Zapisz();}
        catch(Exception blad){ostrzezenie="Nie zapisano ustawień. "+blad.Message+Environment.NewLine;}
        zajety=true;
        var zrodlo=anulowanie=new CancellationTokenSource();
        var przycisk=Kontrolka<Button>("Odswiez");
        object etykieta=przycisk.Content;
        przycisk.Content="Postęp i anulowanie";
        string wynik;
        var szczegoly=new List<string>();
        try{
            StanSkanu(skanuj?"Rozpoczynam skan…":"Aktualizuję widok zapisanych wyników…");
            var pokaz=Program.OgranicznikPostepu(tekst=>Okno.Dispatcher.BeginInvoke(new Action(()=>{
                if(anulowanie==zrodlo&&!zrodlo.IsCancellationRequested&&!zamykanie)StanSkanu(tekst);
            })));
            wynik=await Task.Run(()=>{
                if(skanuj)return Skaner.SkanujWspolnie(profil.Zakresy,profil.PelneHashe,zrodlo.Token,pokaz,szczegoly);
                Skaner.OdswiezWyniki(zrodlo.Token);
                return "Zastosowano ustawienia. Widok korzysta z zapisanych wyników.";
            });
        }catch(OperationCanceledException){wynik="Anulowano. Zachowano poprzednie wyniki nieukończonego zakresu.";}
        catch(OdmowaSkanu blad){wynik=blad.Message;}
        catch(Exception blad){wynik="Nie udało się dokończyć operacji. Poprzednie wyniki zostały zachowane.";szczegoly.Add(blad.Message);}
        finally{
            zajety=false;anulowanie=null;zrodlo.Dispose();przycisk.Content=etykieta;
        }
        if(zamykanie)return;
        ZaladujDyski();OdswiezListe();StanSkanu(ostrzezenie+wynik,String.Join(Environment.NewLine,szczegoly));
    }

    // Formularz przechowuje własny wybór. Zmiana zaznaczenia nie wpływa na trwające odczyty indeksu.
    sealed class EdytorSkanu : Window {
        readonly OknoGlowne glowne;
        readonly StackPanel formularz=new StackPanel();
        readonly ComboBox profile=new ComboBox(),start=new ComboBox();
        readonly TextBox nazwa=new TextBox {MaxLength=80,Margin=new Thickness(3),VerticalContentAlignment=VerticalAlignment.Center};
        readonly CheckBox hashe=new CheckBox {Content="Potwierdzaj duplikaty pełnym SHA-256"};
        readonly CheckBox tylkoWybrane=new CheckBox {Content="Porównuj tylko zaznaczone lokalizacje"};
        readonly CheckBox ukryj=new CheckBox {Content="Ukryj odłączone dyski"};
        readonly TextBlock postep=Program.Tekst("",13,"#EEE0CD");
        readonly ProgressBar pasek=new ProgressBar {Height=3,Foreground=Program.Kolor("#6BB0FC"),Background=Program.Kolor("#493A2C")};
        // Pole tylko do odczytu, żeby szczegóły dało się zaznaczyć i skopiować.
        readonly TextBox szczegoly=new TextBox {IsReadOnly=true,TextWrapping=TextWrapping.Wrap,MaxHeight=110,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,FontSize=12};
        readonly Expander wiecej=new Expander {Header="Więcej szczegółów",Visibility=Visibility.Collapsed,Foreground=Program.Kolor("#CCBCA9")};
        readonly Button usun,zapisz,zastosuj,skanuj,anuluj;
        readonly ListaSciezek zakresy,wyjatki;
        readonly ProfilSkanowania poczatkowy;
        bool odtwarzanie;
        Wyglad Ustawienia {get{return Kafelki.Ustawienia;}}
        ProfilSkanowania Wybrany {get{return profile.SelectedIndex>0?Ustawienia.ProfileSkanowania[profile.SelectedIndex-1]:null;}}

        internal EdytorSkanu(OknoGlowne wlasciciel,string[] dyskiTestowe=null){
            glowne=wlasciciel;if(glowne.Okno.IsVisible)Owner=glowne.Okno;Title="Foldex • Skanowanie";
            WindowStartupLocation=Program.Wysrodkuj;Left=Program.StartX;Top=Program.StartY;
            MinWidth=660;MinHeight=450;Width=Math.Min(990,SystemParameters.WorkArea.Width-24);Height=Math.Min(756,SystemParameters.WorkArea.Height-24);
            Background=Program.Kolor("#221A12");Foreground=Brushes.White;FontSize=13;Resources=Program.Zasoby;
            var uklad=new DockPanel {Margin=new Thickness(20,14,20,16)};
            Content=new Grid {Children={uklad}};
            var tytul=Program.Tekst("Skanowanie dysków i folderów",23,"#F9F7F3");tytul.FontWeight=FontWeights.SemiBold;
            DockPanel.SetDock(tytul,Dock.Top);uklad.Children.Add(tytul);
            var stopka=new StackPanel {Margin=new Thickness(0,8,0,0)};
            DockPanel.SetDock(stopka,Dock.Bottom);uklad.Children.Add(stopka);
            stopka.Children.Add(pasek);
            stopka.Children.Add(new ScrollViewer {MaxHeight=82,MinHeight=30,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=postep});
            wiecej.Content=szczegoly;stopka.Children.Add(wiecej);
            var akcje=new WrapPanel {HorizontalAlignment=HorizontalAlignment.Right};
            stopka.Children.Add(akcje);
            zastosuj=DodajPrzycisk(akcje,"Zastosuj bez skanu",()=>Zastosuj(false));
            anuluj=DodajPrzycisk(akcje,"Anuluj skan",glowne.PrzerwijSkan,"#955009");
            skanuj=DodajPrzycisk(akcje,"Skanuj zaznaczone",()=>Zastosuj(true),"#145EB3");
            skanuj.ToolTip="Ctrl + Enter";anuluj.ToolTip="Esc";
            uklad.Children.Add(new ScrollViewer {Content=formularz,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Focusable=false});

            var panelProfilu=new StackPanel();
            panelProfilu.Children.Add(Kolumny(Podpis("Profil skanowania",profile),Podpis("Nazwa profilu",nazwa),Podpis("Odświeżanie przy uruchomieniu",start)));
            var zarzadzanie=new WrapPanel();
            DodajPrzycisk(zarzadzanie,"Nowy profil",()=>{profile.SelectedIndex=-1;Wczytaj(new ProfilSkanowania {PelneHashe=Program.Ustawienia.pelneHashePrzyOdswiezaniu});nazwa.Focus();});
            zapisz=DodajPrzycisk(zarzadzanie,"Zapisz profil",Zapisz,"#156849");zapisz.ToolTip="Ctrl + S";
            usun=DodajPrzycisk(zarzadzanie,"Usuń profil",Usun,"#A03537");
            panelProfilu.Children.Add(zarzadzanie);formularz.Children.Add(Ramka(panelProfilu));
            zakresy=new ListaSciezek(false,PokazStan);
            wyjatki=new ListaSciezek(true,PokazStan);
            formularz.Children.Add(Kolumny(Ramka(zakresy),Ramka(wyjatki)));
            var opcje=new WrapPanel();opcje.Children.Add(hashe);opcje.Children.Add(tylkoWybrane);opcje.Children.Add(ukryj);
            formularz.Children.Add(opcje);
            formularz.Children.Add(Program.Tekst("Domyślnie porównujemy z całym zapisanym indeksem, z pominięciem wyjątków. Skan odczytuje pliki wyłącznie w zaznaczonych lokalizacjach.",12,"#CCBCA9"));

            if(dyskiTestowe!=null)zakresy.Dyski(dyskiTestowe);
            else Loaded+=async(s,e)=>{
                try{
                    var dyski=await Task.Run(()=>DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed||d.DriveType==DriveType.Removable).Select(d=>d.Name).ToArray());
                    if(IsLoaded)zakresy.Dyski(dyski);
                }catch(IOException blad){PokazStan("Nie udało się odczytać dysków. "+blad.Message);}
                catch(UnauthorizedAccessException blad){PokazStan(blad.Message);}
            };
            if(dyskiTestowe==null){
                var zaznaczenie=glowne.zaznaczone.Where(w=>w.Rodzaj=="folder").Select(w=>w.Sciezka).ToList();
                if(zaznaczenie.Count>0)DodajPrzycisk(zakresy.Skroty,"Dodaj zaznaczone foldery",()=>zakresy.Dodaj(zaznaczenie));
                if(!String.IsNullOrEmpty(glowne.folder))DodajPrzycisk(zakresy.Skroty,"Bieżący folder",()=>zakresy.Dodaj(new[]{glowne.folder}));
            }
            poczatkowy=new ProfilSkanowania {Zakresy=Ustawienia.ZakresySkanu,Wykluczenia=Ustawienia.WykluczeniaSkanu,
                TylkoZaznaczone=Ustawienia.TylkoZaznaczone,UkryjOdlaczone=Ustawienia.UkryjOdlaczone,PelneHashe=Program.Ustawienia.pelneHashePrzyOdswiezaniu};
            if(Ustawienia.OstatniSkan==null&&poczatkowy.Zakresy.Count==0&&!String.IsNullOrEmpty(glowne.folder)&&dyskiTestowe==null)
                poczatkowy.Zakresy=new List<string>{glowne.folder};
            profile.SelectionChanged+=(s,e)=>{if(!odtwarzanie&&profile.SelectedIndex>=0)Wczytaj(Wybrany??Ustawienia.OstatniSkan??poczatkowy);};
            start.SelectionChanged+=(s,e)=>{if(!odtwarzanie&&start.SelectedIndex>=0)UstawStart();};
            var aktywny=glowne.zajety?ProfilSkanowania.Startowy(Ustawienia):null;
            OdswiezProfile(aktywny);
            Wczytaj(aktywny??Ustawienia.OstatniSkan??poczatkowy);
            PokazStan(glowne.komunikatSkanu??"Wybierz lokalizacje do skanowania lub zastosuj profil do zapisanych wyników.",glowne.szczegolySkanu);
            PreviewKeyDown+=(s,e)=>{if(ObsluzKlawisz(e.Key,Keyboard.Modifiers))e.Handled=true;};
        }

        internal bool ObsluzKlawisz(Key klawisz,ModifierKeys modyfikatory){
            if(klawisz==Key.Escape&&!(profile.IsDropDownOpen||start.IsDropDownOpen)){
                if(glowne.zajety)glowne.PrzerwijSkan();else Close();
                return true;
            }
            if(glowne.zajety||modyfikatory!=ModifierKeys.Control)return false;
            if(klawisz==Key.Enter){Zastosuj(true);return true;}
            if(klawisz==Key.S){Zapisz();return true;}
            return false;
        }

        static Border Ramka(UIElement tresc){
            return new Border {Background=Program.Kolor("#30261C"),BorderBrush=Program.Kolor("#584634"),
                BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(8),Padding=new Thickness(12,9,12,10),
                Margin=new Thickness(3,5,3,5),Child=tresc};
        }

        static Grid Kolumny(params UIElement[] elementy){
            var panel=new Grid();
            foreach(var element in elementy){
                Grid.SetColumn(element,panel.ColumnDefinitions.Count);
                panel.ColumnDefinitions.Add(new ColumnDefinition());panel.Children.Add(element);
            }
            return panel;
        }

        static StackPanel Podpis(string tekst,Control element){
            var panel=new StackPanel();
            var etykieta=Program.Tekst(tekst,12,"#DDCEBA");etykieta.Margin=new Thickness(4,0,0,2);
            panel.Children.Add(etykieta);panel.Children.Add(element);AutomationProperties.SetName(element,tekst);
            element.MinHeight=34;
            return panel;
        }

        static Button DodajPrzycisk(Panel panel,string tekst,Action akcja,string kolor=null){
            var przycisk=Program.Przycisk(tekst,akcja);
            if(kolor!=null){przycisk.Background=przycisk.BorderBrush=Program.Kolor(kolor);przycisk.FontWeight=FontWeights.SemiBold;}
            panel.Children.Add(przycisk);return przycisk;
        }

        void OdswiezProfile(ProfilSkanowania profil){
            odtwarzanie=true;
            var nazwy=Ustawienia.ProfileSkanowania.Select(p=>p.Nazwa).ToArray();
            profile.ItemsSource=new[]{"Ostatni wybór"}.Concat(nazwy).ToArray();
            start.ItemsSource=new[]{"Ręcznie"}.Concat(nazwy.Select(n=>"Skanuj • "+n)).ToArray();
            profile.SelectedIndex=1+Ustawienia.ProfileSkanowania.IndexOf(profil);
            start.SelectedIndex=1+Ustawienia.ProfileSkanowania.IndexOf(ProfilSkanowania.Startowy(Ustawienia));
            odtwarzanie=false;
        }

        void Wczytaj(ProfilSkanowania profil){
            nazwa.Text=Wybrany==null?"":profil.Nazwa;
            usun.IsEnabled=Wybrany!=null;
            zakresy.Wczytaj(profil.Zakresy);wyjatki.Wczytaj(profil.Wykluczenia);
            hashe.IsChecked=profil.PelneHashe;tylkoWybrane.IsChecked=profil.TylkoZaznaczone;ukryj.IsChecked=profil.UkryjOdlaczone;
            PokazStan("Wybierz „Zastosuj bez skanu”, aby zobaczyć zapisane wyniki dla tego wyboru.");
        }

        ProfilSkanowania Odczytaj(){
            return new ProfilSkanowania {Nazwa=nazwa.Text.Trim(),Zakresy=zakresy.Odczytaj(),Wykluczenia=wyjatki.Odczytaj(),
                PelneHashe=hashe.IsChecked==true,TylkoZaznaczone=tylkoWybrane.IsChecked==true,UkryjOdlaczone=ukryj.IsChecked==true};
        }

        void Zastosuj(bool skanujPliki){
            try{glowne.WykonajSkan(Odczytaj(),skanujPliki,false);}
            catch(Exception blad){PokazStan(blad.Message);}
        }

        bool ZachowajZmiany(Action zmiana){
            var przed=Ustawienia.ProfileSkanowania.ToList();
            string startowy=Ustawienia.ProfilStartowy;bool odswiezaj=Ustawienia.OdswiezPrzyStarcie;
            var wybrany=Wybrany;
            try{zmiana();Kafelki.Zapisz();return true;}
            catch(Exception blad){
                Ustawienia.ProfileSkanowania=przed;Ustawienia.ProfilStartowy=startowy;Ustawienia.OdswiezPrzyStarcie=odswiezaj;
                OdswiezProfile(wybrany);PokazStan("Nie zapisano zmian. "+blad.Message);return false;
            }
        }

        void Zapisz(){
            ProfilSkanowania profil=null;
            if(!ZachowajZmiany(()=>{profil=Odczytaj();profil.ZapiszProfil(Ustawienia,Wybrany);}))return;
            OdswiezProfile(profil);Wczytaj(profil);PokazStan("Zapisano profil „"+profil.Nazwa+"”.");
        }

        void Usun(){
            var profil=Wybrany;if(profil==null)return;
            string opis="Usunąć profil „"+profil.Nazwa+"”? Zapisane wyniki i pliki pozostaną bez zmian.";
            if(ProfilSkanowania.Startowy(Ustawienia)==profil)opis+=" Automatyczne odświeżanie zostanie wyłączone.";
            if(MessageBox.Show(this,opis,"Usuń profil",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            if(!ZachowajZmiany(()=>profil.UsunProfil(Ustawienia)))return;
            OdswiezProfile(null);Wczytaj(Ustawienia.OstatniSkan??poczatkowy);PokazStan("Usunięto profil.");
        }

        void UstawStart(){
            var profil=start.SelectedIndex==0?null:Ustawienia.ProfileSkanowania[start.SelectedIndex-1];
            if(!ZachowajZmiany(()=>{
                if(profil!=null)profil.Sprawdz(true);
                Ustawienia.ProfilStartowy=profil==null?null:profil.Nazwa;
                Ustawienia.OdswiezPrzyStarcie=profil!=null;
            }))return;
            PokazStan(profil==null?"Odświeżanie ręczne.":"Po uruchomieniu w tle odświeży się profil „"+profil.Nazwa+"”.");
        }

        internal void PokazStan(string tekst){PokazStan(tekst,null);}
        internal void PokazStan(string tekst,string opisTechniczny){
            postep.Text=tekst;
            szczegoly.Text=opisTechniczny??"";wiecej.IsExpanded=false;
            wiecej.Visibility=String.IsNullOrEmpty(opisTechniczny)?Visibility.Collapsed:Visibility.Visible;
            bool trwa=glowne.zajety;
            formularz.IsEnabled=skanuj.IsEnabled=zastosuj.IsEnabled=!trwa;
            pasek.IsIndeterminate=trwa;
            anuluj.IsEnabled=trwa&&glowne.anulowanie!=null&&!glowne.anulowanie.IsCancellationRequested;
        }

        sealed class ListaSciezek : StackPanel {
            internal readonly WrapPanel Skroty=new WrapPanel();
            readonly StackPanel wpisy=new StackPanel();
            readonly TextBox pole=new TextBox {AcceptsReturn=true,MaxLines=2,VerticalContentAlignment=VerticalAlignment.Center,Margin=new Thickness(3)};
            readonly ScrollViewer przewijanie=new ScrollViewer {Height=123,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Focusable=false};
            readonly bool wyjatki;
            readonly Action<string> komunikat;
            string[] dyski=new string[0];
            IEnumerable<CheckBox> Pozycje {get{return wpisy.Children.OfType<CheckBox>();}}

            internal ListaSciezek(bool wykluczenia,Action<string> pokaz){
                wyjatki=wykluczenia;komunikat=pokaz;
                string tytul=wyjatki?"Wyjątki":"Dyski i foldery";
                var opis=Program.Tekst(tytul,17,"#F9F7F3");opis.FontWeight=FontWeights.SemiBold;Children.Add(opis);
                Children.Add(Program.Tekst(wyjatki?"Pomijaj zaznaczone foldery wraz z zawartością.":"Zaznacz dyski lub upuść tu kilka folderów.",12,"#CCBCA9"));
                przewijanie.Content=wpisy;
                Children.Add(new Border {Background=Program.Kolor("#211A12"),CornerRadius=new CornerRadius(5),Padding=new Thickness(3),Child=przewijanie,Margin=new Thickness(3,5,3,7)});
                var wiersz=new DockPanel();
                var przyciski=new StackPanel {Orientation=Orientation.Horizontal};
                DodajPrzycisk(przyciski,"Dodaj",()=>Dodaj(new[]{pole.Text}));
                DodajPrzycisk(przyciski,"Wybierz…",WybierzFolder);
                DockPanel.SetDock(przyciski,Dock.Right);wiersz.Children.Add(przyciski);
                AutomationProperties.SetName(pole,tytul+" • ścieżka");
                pole.ToolTip="Wpisz ścieżkę i naciśnij Enter. Możesz wkleić kilka ścieżek, każdą w osobnym wierszu.";
                pole.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Enter&&Keyboard.Modifiers==ModifierKeys.None){e.Handled=true;Dodaj(new[]{pole.Text});}};
                PrzyjmujFolder(pole);
                wiersz.Children.Add(pole);Children.Add(wiersz);Children.Add(Skroty);
                if(wyjatki){
                    Skrot("Program Files",Environment.SpecialFolder.ProgramFiles);
                    Skrot("Program Files (x86)",Environment.SpecialFolder.ProgramFilesX86);
                    Skrot("Dokumenty",Environment.SpecialFolder.MyDocuments);
                }else DodajPrzycisk(Skroty,"Wszystkie dyski",()=>Dodaj(dyski));
                DodajPrzycisk(Skroty,"Odznacz wszystko",()=>{foreach(var wpis in Pozycje)wpis.IsChecked=false;});
                Background=Brushes.Transparent;AllowDrop=true;
                PreviewDragOver+=(s,e)=>{
                    if(!e.Data.GetDataPresent(DataFormats.FileDrop))return;
                    e.Effects=EfektOdczytu(e.Data,e.AllowedEffects);e.Handled=true;
                };
                PreviewDrop+=(s,e)=>{
                    var sciezki=SciezkiZPrzeciagania(e.Data);
                    if(sciezki.Count==0||(sciezki.Count==1&&pole.IsMouseOver))return;
                    e.Effects=EfektOdczytu(e.Data,e.AllowedEffects);e.Handled=true;
                    if(e.Effects!=DragDropEffects.None)Dodaj(sciezki.Select(FolderDlaUpuszczonego));
                };
            }

            void Skrot(string tekst,Environment.SpecialFolder rodzaj){
                string adres=Environment.GetFolderPath(rodzaj,Environment.SpecialFolderOption.DoNotVerify);
                if(!String.IsNullOrEmpty(adres))DodajPrzycisk(Skroty,tekst,()=>Dodaj(new[]{adres})).ToolTip=adres;
            }

            void WybierzFolder(){
                using(var dialog=new System.Windows.Forms.FolderBrowserDialog {ShowNewFolderButton=false,Description=wyjatki?"Wybierz folder do pominięcia":"Dodaj folder do skanowania"}){
                    if(dialog.ShowDialog()==System.Windows.Forms.DialogResult.OK)Dodaj(new[]{dialog.SelectedPath});
                }
            }

            internal void Dyski(string[] dostepne){
                dyski=dostepne;
                foreach(string dysk in dyski)Umiesc(dysk,false);
            }

            void Umiesc(string sciezka,bool zaznacz){
                var pozycja=Pozycje.FirstOrDefault(p=>String.Equals((string)p.Tag,sciezka,StringComparison.OrdinalIgnoreCase));
                if(pozycja==null){
                    string opis=sciezka+(Nosniki.Odlaczony(sciezka)?"   •   Odłączony":"");
                    var tekst=new TextBlock {Text=opis,TextTrimming=TextTrimming.CharacterEllipsis};
                    pozycja=new CheckBox {Tag=sciezka,Content=tekst,ToolTip=sciezka,HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(5,1,1,1)};
                    AutomationProperties.SetName(pozycja,opis);wpisy.Children.Add(pozycja);
                }
                if(zaznacz)pozycja.IsChecked=true;
            }

            internal void Wczytaj(List<string> sciezki){
                wpisy.Children.Clear();pole.Clear();
                foreach(string dysk in dyski)Umiesc(dysk,false);
                foreach(string adres in sciezki??new List<string>())Umiesc(adres,true);
                przewijanie.ScrollToTop();
            }

            internal void Dodaj(IEnumerable<string> sciezki){
                try{
                    var adresy=sciezki.SelectMany(s=>(s??"").Split(new[]{'\n','\r'},StringSplitOptions.RemoveEmptyEntries))
                        .Select(s=>ProfilSkanowania.Sciezka(s,wyjatki)).ToArray();
                    if(adresy.Length==0)throw new ArgumentException("Wpisz pełną ścieżkę folderu.");
                    foreach(string adres in adresy)Umiesc(adres,true);
                    pole.Clear();przewijanie.ScrollToBottom();
                    komunikat((wyjatki?"Zaznaczone wyjątki":"Zaznaczone lokalizacje")+" • "+Pozycje.Count(p=>p.IsChecked==true));
                }catch(Exception blad){komunikat(blad.Message);}
            }

            internal List<string> Odczytaj(){
                if(!String.IsNullOrWhiteSpace(pole.Text)){
                    Dodaj(new[]{pole.Text});
                    if(!String.IsNullOrWhiteSpace(pole.Text))throw new ArgumentException("Popraw ścieżkę w polu lub je wyczyść.");
                }
                return Pozycje.Where(p=>p.IsChecked==true).Select(p=>(string)p.Tag).ToList();
            }
        }
    }
}
}
