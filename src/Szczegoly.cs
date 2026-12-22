using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

namespace Foldex {
public sealed class UkladKolumn {
    public string Pole {get;set;} public double Szerokosc {get;set;} public int Kolejnosc {get;set;} public bool Widoczna {get;set;}
}
public sealed class UkladFolderu {
    public string Sortowanie {get;set;} public bool Malejaco {get;set;} public double Skala {get;set;}
    public UkladFolderu(){Sortowanie="Nazwa";Skala=100;}
}
public static class SortowanieElementow {
    [DllImport("shlwapi.dll",CharSet=CharSet.Unicode,EntryPoint="StrCmpLogicalW")] static extern int PorownajNazwy(string pierwsza,string druga);
    public static int Porownaj(Wiersz pierwszy,Wiersz drugi,string pole,bool malejaco,bool foldery){
        if(foldery&&(pierwszy.Rodzaj=="folder")!=(drugi.Rodzaj=="folder"))return pierwszy.Rodzaj=="folder"?-1:1;
        int wynik;
        switch(pole){
            case "Rozmiar":wynik=pierwszy.Rozmiar.CompareTo(drugi.Rozmiar);break;
            case "Zmiana":wynik=pierwszy.Zmiana.CompareTo(drugi.Zmiana);break;
            case "Utworzenie":wynik=Nullable.Compare(pierwszy.Utworzenie,drugi.Utworzenie);break;
            case "Pliki":wynik=pierwszy.Pliki.CompareTo(drugi.Pliki);break;
            case "Podfoldery":wynik=pierwszy.Podfoldery.CompareTo(drugi.Podfoldery);break;
            case "Kopie":wynik=pierwszy.Kopie.CompareTo(drugi.Kopie);break;
            case "Wymiary":wynik=pierwszy.Piksele.CompareTo(drugi.Piksele);break;
            case "Czas":wynik=pierwszy.Sekundy.CompareTo(drugi.Sekundy);break;
            case "TypTekst":wynik=PorownajNazwy(pierwszy.TypTekst,drugi.TypTekst);break;
            case "Rozszerzenie":wynik=PorownajNazwy(pierwszy.Rozszerzenie,drugi.Rozszerzenie);break;
            case "Sciezka":wynik=PorownajNazwy(pierwszy.Sciezka,drugi.Sciezka);break;
            case "StatusDuplikatu":wynik=PorownajNazwy(pierwszy.StatusDuplikatu,drugi.StatusDuplikatu);break;
            case "Oznaczenia":wynik=PorownajNazwy(pierwszy.Oznaczenia??"",drugi.Oznaczenia??"");break;
            default:wynik=PorownajNazwy(pierwszy.Nazwa,drugi.Nazwa);break;
        }
        if(wynik==0)wynik=PorownajNazwy(pierwszy.Sciezka,drugi.Sciezka);
        return malejaco?-Math.Sign(wynik):Math.Sign(wynik);
    }
    // Typ i format są wyliczane z rozszerzenia; przy sortowaniu liczymy je raz na wiersz, a nie przy każdym porównaniu (200 tys. wierszy: 21 s → ułamek).
    public static void Sortuj(List<Wiersz> dane,string pole,bool malejaco,bool foldery){
        if(pole!="TypTekst"&&pole!="Rozszerzenie"){dane.Sort((pierwszy,drugi)=>Porownaj(pierwszy,drugi,pole,malejaco,foldery));return;}
        bool typ=pole=="TypTekst";var pary=new KeyValuePair<string,Wiersz>[dane.Count];
        for(int i=0;i<pary.Length;i++)pary[i]=new KeyValuePair<string,Wiersz>(typ?dane[i].TypTekst:dane[i].Rozszerzenie,dane[i]);
        Array.Sort(pary,(a,b)=>{
            if(foldery&&(a.Value.Rodzaj=="folder")!=(b.Value.Rodzaj=="folder"))return a.Value.Rodzaj=="folder"?-1:1;
            int wynik=PorownajNazwy(a.Key,b.Key);if(wynik==0)wynik=PorownajNazwy(a.Value.Sciezka,b.Value.Sciezka);
            return malejaco?-Math.Sign(wynik):Math.Sign(wynik);});
        for(int i=0;i<pary.Length;i++)dane[i]=pary[i].Value;
    }
    public static void UzupelnijMetadane(List<Wiersz> dane,System.Threading.CancellationToken token){
        var braki=dane.Where(w=>w.Rodzaj=="plik"&&w.MetadanePodgladu==null&&!Nosniki.Odlaczony(w.Sciezka)).ToList();if(braki.Count==0)return;
        try{System.Threading.Tasks.Parallel.ForEach(braki,new System.Threading.Tasks.ParallelOptions {MaxDegreeOfParallelism=4,CancellationToken=token},element=>{token.ThrowIfCancellationRequested();try{element.MetadanePodgladu=Kafelki.Metadane(element,token).GetAwaiter().GetResult();}catch(IOException){}catch(UnauthorizedAccessException){}});}
        catch(AggregateException blad){var anulowanie=blad.Flatten().InnerExceptions.OfType<OperationCanceledException>().FirstOrDefault();if(anulowanie!=null)throw anulowanie;throw;}
    }
    public static double SkalaPoKole(double skala,int delta){return Math.Max(70,Math.Min(140,skala+Math.Sign(delta)*5));}
}
public sealed partial class OknoGlowne {
    List<Wiersz> Pobierz(string wybranyTryb,string wybranyFolder,string filtr,bool pokaz,int numerStrony,System.Threading.CancellationToken token=default(System.Threading.CancellationToken)){
        int limit=Program.Ustawienia.rozmiarStrony;
        UkladFolderu uklad;
        if(wybranyTryb=="Folder"||wybranyTryb=="Potwierdzone duplikaty"||wybranyTryb=="Potencjalnie odzyskiwane miejsce"||!Kafelki.Ustawienia.UkladyFolderow.TryGetValue("sekcja:"+wybranyTryb,out uklad))
            return UzupelnijStrone(PobierzSurowe(wybranyTryb,wybranyFolder,filtr,pokaz,numerStrony,limit,token),token);
        string pole=uklad.Sortowanie;bool malejaco=uklad.Malejaco;
        if(pole=="Rozmiar"||pole=="Zmiana")
            return UzupelnijStrone(PobierzSurowe(wybranyTryb,wybranyFolder,filtr,pokaz,numerStrony,limit,token,pole,malejaco),token);
        var dane=PobierzSurowe(wybranyTryb,wybranyFolder,filtr,pokaz,0,int.MaxValue-1,token);
        token.ThrowIfCancellationRequested();
        UzupelnijDaneSortowania(dane,pole,token);
        SortowanieElementow.Sortuj(dane,pole,malejaco,Kafelki.Ustawienia.FolderyNaPoczatku);
        var strona=dane.Skip(numerStrony*limit).Take(limit+1).ToList();
        return pole=="Kopie"||pole=="StatusDuplikatu"?strona:UzupelnijStrone(strona,token);
    }
    // SQLite wyznacza granice strony. Przy remisach zachowujemy naturalną kolejność ścieżek Windows,
    // również gdy pliki o tym samym rozmiarze lub czasie modyfikacji leżą na kilku stronach.
    static List<Wiersz> PobierzStroneLiczbowa(Baza baza,string kolumny,string zrodlo,List<object> parametry,Func<object[],Wiersz> utworz,string pole,bool malejaco,int od,int limit,System.Threading.CancellationToken token){
        string klucz=pole=="Rozmiar"?"rozmiar":"zmiana";
        string kierunek=malejaco?" DESC":" ASC";
        baza.Wykonaj("BEGIN");
        var granice=baza.Zapytaj("SELECT "+klucz+zrodlo+" ORDER BY "+klucz+kierunek+" LIMIT ? OFFSET ?",parametry.Concat(new object[]{limit+1,od}).ToArray());
        if(granice.Count==0){baza.Wykonaj("COMMIT");return new List<Wiersz>();}
        object pierwsza=granice[0][0],ostatnia=granice.Last()[0];
        int pomin=od;
        if(pierwsza!=null&&ostatnia!=null){
            if(od>0)pomin-=Convert.ToInt32(baza.Wartosc("SELECT COUNT(*)"+zrodlo+" AND "+klucz+(malejaco?">?":"<?"),parametry.Concat(new[]{pierwsza}).ToArray()));
            zrodlo+=" AND "+klucz+" BETWEEN ? AND ?";
            parametry.Add(malejaco?ostatnia:pierwsza);parametry.Add(malejaco?pierwsza:ostatnia);
        }
        var wiersze=baza.Zapytaj("SELECT "+kolumny+zrodlo,parametry.ToArray());
        baza.Wykonaj("COMMIT");
        token.ThrowIfCancellationRequested();
        var dane=wiersze.Select(utworz).ToList();
        SortowanieElementow.Sortuj(dane,pole,malejaco,false);
        return dane.Skip(pomin).Take(limit+1).ToList();
    }
    List<Wiersz> UzupelnijStrone(List<Wiersz> dane,System.Threading.CancellationToken token){
        if(!dane.Any(w=>w.Rodzaj=="plik"))return dane;
        using(var baza=new Baza(Program.Indeks,false)){
            baza.UstawAnulowanie(token);
            UzupelnijKopie(baza,dane);
        }
        return dane;
    }
    void UzupelnijDaneSortowania(List<Wiersz> dane,string pole,System.Threading.CancellationToken token=default(System.Threading.CancellationToken)){
        if(pole=="Utworzenie")UzupelnijDatySortowania(dane,token);
        if(pole=="Kopie"||pole=="StatusDuplikatu")UzupelnijStrone(dane,token);
        if(pole=="Wymiary"||pole=="Czas")SortowanieElementow.UzupelnijMetadane(dane,token);
    }
    static void UzupelnijDatySortowania(IEnumerable<Wiersz> dane,System.Threading.CancellationToken token){
        foreach(var element in dane){
            token.ThrowIfCancellationRequested();
            if(element.Utworzenie.HasValue||Nosniki.Odlaczony(element.Sciezka))continue;
            try{
                FileSystemInfo wpis=element.Rodzaj=="folder"?(FileSystemInfo)new DirectoryInfo(element.Sciezka):new FileInfo(element.Sciezka);
                if(wpis.Exists&&(wpis.Attributes&(FileAttributes.Offline|FileAttributes.ReparsePoint))==0&&(((int)wpis.Attributes)&0x440000)==0)element.Utworzenie=wpis.CreationTime;
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    bool budowanieKolumn;UkladFolderu ukladBiezacy=new UkladFolderu();
    string[] polaKolumn={"Nazwa","TypTekst","Rozszerzenie","Rozmiar","Utworzenie","Zmiana","Sciezka","Kopie","StatusDuplikatu","Oznaczenia","Wymiary","Czas","Pliki","Podfoldery"};
    string[] nazwyKolumn={"Nazwa","Typ","Format","Rozmiar","Data utworzenia","Data modyfikacji","Lokalizacja","Liczba kopii","Status duplikatu","Tagi","Wymiary","Czas trwania","Liczba plików","Liczba folderów"};
    string[] tekstKolumn={"Nazwa","TypTekst","Rozszerzenie","RozmiarTekst","UtworzenieTekst","DataTekst","Sciezka","Kopie","StatusDuplikatu","TagiKrotkie","WymiaryTekst","CzasTekst","PlikiTekst","PodfolderyTekst"};
    void WczytajUklad(){UkladFolderu zapisany;ukladBiezacy=Kafelki.Ustawienia.UkladyFolderow.TryGetValue(KluczWidoku(),out zapisany)?zapisany:new UkladFolderu {Sortowanie=tryb=="Folder"?"Nazwa":"",Malejaco=tryb!="Folder"};}
    void ZapiszUklad(){Kafelki.Ustawienia.UkladyFolderow[KluczWidoku()]=ukladBiezacy;Kafelki.Zapisz();}
    readonly DependencyPropertyDescriptor szerokoscKolumny=DependencyPropertyDescriptor.FromProperty(DataGridColumn.WidthProperty,typeof(DataGridColumn));
    void ZmienionoSzerokosc(object nadawca,EventArgs zdarzenie){ZapiszKolumny();}
    void OdlaczSzerokosci(){
        foreach(var kolumna in lista.Columns)szerokoscKolumny.RemoveValueChanged(kolumna,ZmienionoSzerokosc);
    }
    void ZbudujSzczegoly(){
        OdlaczSzerokosci();
        budowanieKolumn=true;lista.Columns.Clear();lista.RowHeight=30;var stylWiersza=new Style(typeof(DataGridRow));stylWiersza.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new Binding("Oznaczenia")));lista.RowStyle=stylWiersza;lista.CanUserReorderColumns=true;lista.CanUserResizeColumns=true;
        for(int i=0;i<polaKolumn.Length;i++){
            string pole=polaKolumn[i];var zapis=Kafelki.Ustawienia.Kolumny.FirstOrDefault(k=>k.Pole==pole);
            DataGridColumn kolumna;
            if(i==0){var szablon=(DataTemplate)System.Windows.Markup.XamlReader.Parse("<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:lokalne='clr-namespace:Foldex;assembly=Foldex'><StackPanel Orientation='Horizontal' ToolTip='{Binding Sciezka}'><Grid Width='28' VerticalAlignment='Center'><lokalne:IkonaPliku Element='{Binding}' Width='20' Height='20' SnapsToDevicePixels='True'/></Grid><StackPanel VerticalAlignment='Center'><TextBlock Text='{Binding Nazwa}' TextTrimming='CharacterEllipsis'/></StackPanel></StackPanel></DataTemplate>");kolumna=new DataGridTemplateColumn {CellTemplate=szablon};}
            else kolumna=new DataGridTextColumn {Binding=new Binding(tekstKolumn[i]),ElementStyle=Program.TekstWysrodkowany()};
            kolumna.Header=nazwyKolumn[i];kolumna.SortMemberPath=pole;kolumna.CanUserSort=true;kolumna.MinWidth=55;kolumna.Width=zapis==null?(i==0?240:i==1?85:i==2?70:i==3?95:140):Math.Max(55,zapis.Szerokosc);kolumna.Visibility=zapis==null?(i<6?Visibility.Visible:Visibility.Collapsed):(zapis.Widoczna?Visibility.Visible:Visibility.Collapsed);lista.Columns.Add(kolumna);
            szerokoscKolumny.AddValueChanged(kolumna,ZmienionoSzerokosc);
        }
        foreach(var zapis in Kafelki.Ustawienia.Kolumny.OrderBy(k=>k.Kolejnosc)){var kolumna=lista.Columns.FirstOrDefault(k=>k.SortMemberPath==zapis.Pole);if(kolumna!=null)kolumna.DisplayIndex=Math.Max(0,Math.Min(lista.Columns.Count-1,zapis.Kolejnosc));}
        budowanieKolumn=false;StrzalkiSortowania();
    }
    void ZapiszKolumny(){if(budowanieKolumn||WidokDuplikatow())return;Kafelki.Ustawienia.Kolumny=lista.Columns.Select(k=>new UkladKolumn {Pole=k.SortMemberPath,Szerokosc=k.ActualWidth>0?k.ActualWidth:k.Width.Value,Kolejnosc=k.DisplayIndex,Widoczna=k.Visibility==Visibility.Visible}).ToList();zapisSkali.Stop();zapisSkali.Start();}
    void StrzalkiSortowania(){foreach(var kolumna in lista.Columns)kolumna.SortDirection=kolumna.SortMemberPath==ukladBiezacy.Sortowanie?(ukladBiezacy.Malejaco?ListSortDirection.Descending:ListSortDirection.Ascending):(ListSortDirection?)null;}
    void UstawSortowanie(string pole,bool? malejaco=null){ukladBiezacy.Malejaco=malejaco??(ukladBiezacy.Sortowanie==pole&&!ukladBiezacy.Malejaco);ukladBiezacy.Sortowanie=pole;ZapiszUklad();ZapamietajStan();OdswiezListe();}
    ContextMenu MenuKolumn(){var menu=new ContextMenu();foreach(var kolumna in lista.Columns){var pozycja=new MenuItem {Header=kolumna.Header,IsCheckable=true,IsChecked=kolumna.Visibility==Visibility.Visible};pozycja.Click+=(s,e)=>{kolumna.Visibility=pozycja.IsChecked?Visibility.Visible:Visibility.Collapsed;ZapiszKolumny();foreach(var wiersz in Potomkowie(lista).OfType<DataGridRow>())UzupelnijWiersz(wiersz);};menu.Items.Add(pozycja);}return menu;}
    void PrzygotujSzczegoly(){
        Okno.Closed+=(s,e)=>OdlaczSzerokosci();
        lista.LoadingRow+=(s,e)=>UzupelnijWiersz(e.Row);
        lista.UnloadingRow+=(s,e)=>AnulujOdczytWiersza(e.Row);
        lista.Sorting+=(s,e)=>{if(WidokDuplikatow())return;e.Handled=true;UstawSortowanie(e.Column.SortMemberPath);};
        lista.ColumnReordered+=(s,e)=>ZapiszKolumny();
        lista.AddHandler(UIElement.PreviewMouseRightButtonDownEvent,new MouseButtonEventHandler((s,e)=>{var naglowek=Potomkowie(lista).OfType<DataGridColumnHeader>().FirstOrDefault(k=>k.IsMouseOver);if(naglowek!=null){e.Handled=true;var menu=MenuKolumn();menu.PlacementTarget=naglowek;menu.IsOpen=true;}}));
        lista.SelectionChanged+=(s,e)=>{if(lista.Visibility!=Visibility.Visible)return;zaznaczone=new HashSet<Wiersz>(lista.SelectedItems.Cast<Wiersz>());PokazInformacjeZaznaczenia();};
        var wyswietl=Kontrolka<Button>("MenuWyswietl");wyswietl.Click+=(s,e)=>{
            var menu=new ContextMenu();string[] nazwy={"Bardzo duże ikony","Duże ikony","Średnie ikony","Małe ikony"};double[] skale={140,110,90,75};
            for(int i=0;i<nazwy.Length;i++){double skala=skale[i];var pozycja=new MenuItem {Header=nazwy[i]};pozycja.Click+=(a,b)=>{wyborWidoku.SelectedItem="Duże kafelki";skalaKafelkow.Value=skala;};menu.Items.Add(pozycja);}
            menu.Items.Add(new Separator());foreach(string nazwa in new[]{"Szczegóły","Kompaktowe kafelki"}){var pozycja=new MenuItem {Header=nazwa};pozycja.Click+=(a,b)=>wyborWidoku.SelectedItem=nazwa=="Szczegóły"?"Lista szczegółowa":nazwa;menu.Items.Add(pozycja);}
            menu.Items.Add(new Separator());var panel=new MenuItem {Header="Panel informacji",IsCheckable=true,IsChecked=Kafelki.Ustawienia.PanelSzczegolow};panel.Click+=(a,b)=>{Kafelki.Ustawienia.PanelSzczegolow=panel.IsChecked;PokazPanelSzczegolow();Kafelki.Zapisz();};menu.Items.Add(panel);wyswietl.ContextMenu=menu;menu.PlacementTarget=wyswietl;menu.IsOpen=true;
        };
        var sortuj=Kontrolka<Button>("MenuSortuj");sortuj.Click+=(s,e)=>{var menu=new ContextMenu();for(int i=0;i<6;i++){string pole=polaKolumn[i];var pozycja=new MenuItem {Header=nazwyKolumn[i],IsCheckable=true,IsChecked=ukladBiezacy.Sortowanie==pole};pozycja.Click+=(a,b)=>UstawSortowanie(pole,false);menu.Items.Add(pozycja);}menu.Items.Add(new Separator());foreach(bool malejaco in new[]{false,true}){var pozycja=new MenuItem {Header=malejaco?"Malejąco":"Rosnąco",IsCheckable=true,IsChecked=ukladBiezacy.Malejaco==malejaco};pozycja.Click+=(a,b)=>UstawSortowanie(ukladBiezacy.Sortowanie,malejaco);menu.Items.Add(pozycja);}var foldery=new MenuItem {Header="Foldery zawsze na początku",IsCheckable=true,IsChecked=Kafelki.Ustawienia.FolderyNaPoczatku};foldery.Click+=(a,b)=>{Kafelki.Ustawienia.FolderyNaPoczatku=foldery.IsChecked;UstawSortowanie(ukladBiezacy.Sortowanie,ukladBiezacy.Malejaco);};menu.Items.Add(foldery);menu.PlacementTarget=sortuj;menu.IsOpen=true;};
        kafelki.PreviewMouseWheel+=(s,e)=>{if((Keyboard.Modifiers&ModifierKeys.Control)==0)return;e.Handled=true;skalaKafelkow.Value=SortowanieElementow.SkalaPoKole(skalaKafelkow.Value,e.Delta);};
        PrzygotujPanelInformacji();PokazPanelSzczegolow();
    }
    readonly Dictionary<DataGridRow,System.Threading.CancellationTokenSource> odczytyWierszy=new Dictionary<DataGridRow,System.Threading.CancellationTokenSource>();
    void AnulujOdczytWiersza(DataGridRow wiersz){System.Threading.CancellationTokenSource zrodlo;if(odczytyWierszy.TryGetValue(wiersz,out zrodlo)){odczytyWierszy.Remove(wiersz);zrodlo.Cancel();zrodlo.Dispose();}}
    async void UzupelnijWiersz(DataGridRow wiersz){
        AnulujOdczytWiersza(wiersz);
        var element=wiersz.Item as Wiersz;if(element==null||element.Rodzaj!="plik"||Nosniki.Odlaczony(element.Sciezka)||!lista.Columns.Any(k=>k.Visibility==Visibility.Visible&&(k.SortMemberPath=="Wymiary"||k.SortMemberPath=="Czas")))return;
        if(element.MetadanePodgladu==null){var zrodlo=new System.Threading.CancellationTokenSource();odczytyWierszy[wiersz]=zrodlo;
            try{element.MetadanePodgladu=await Kafelki.Metadane(element,zrodlo.Token);}catch(OperationCanceledException){return;}catch(IOException){return;}catch(UnauthorizedAccessException){return;}
            finally{System.Threading.CancellationTokenSource biezace;if(odczytyWierszy.TryGetValue(wiersz,out biezace)&&biezace==zrodlo){odczytyWierszy.Remove(wiersz);zrodlo.Dispose();}}}
        try{if(!Object.ReferenceEquals(wiersz.Item,element))return;foreach(var tekst in Potomkowie(wiersz).OfType<TextBlock>()){var powiazanie=tekst.GetBindingExpression(TextBlock.TextProperty);if(powiazanie!=null)powiazanie.UpdateTarget();}}catch(IOException){}catch(UnauthorizedAccessException){}
    }
    Wiersz KotwicaWidoczna(){if(lista.Visibility==Visibility.Visible){var wiersz=Potomkowie(lista).OfType<DataGridRow>().FirstOrDefault(r=>r.IsVisible&&r.TransformToAncestor(lista).Transform(new Point()).Y>=0);return wiersz==null?lista.SelectedItem as Wiersz:wiersz.Item as Wiersz;}var scroll=ScrollWidoku();var rzedy=kafelki.ItemsSource as List<DaneRzedu>;if(scroll==null||rzedy==null||rzedy.Count==0)return null;int indeks=Math.Max(0,Math.Min(rzedy.Count-1,(int)scroll.VerticalOffset));return rzedy[indeks].Elementy.FirstOrDefault();}
    void PrzywrocKotwice(Wiersz element){if(element==null)return;Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{if(lista.Visibility==Visibility.Visible)lista.ScrollIntoView(element);else{var rzedy=kafelki.ItemsSource as List<DaneRzedu>;if(rzedy==null)return;int indeks=rzedy.FindIndex(r=>r.Elementy.Contains(element));var scroll=ScrollWidoku();if(scroll!=null&&indeks>=0)scroll.ScrollToVerticalOffset(indeks);}}));}
}
}
