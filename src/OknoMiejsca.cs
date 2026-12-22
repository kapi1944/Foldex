using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Foldex {
// Okno „Miejsce”: ile zajmują pliki pomocnicze aplikacji i czyszczenie ich po potwierdzeniu (logika w MiejsceAplikacji.cs).
public sealed partial class OknoGlowne {
    Window oknoMiejsca;
    void PrzygotujMiejsceAplikacji(){
        var wyglad=Kontrolka<Button>("Wyglad");var pasek=wyglad==null?null:wyglad.Parent as Panel;if(pasek==null)return;
        var przycisk=new Button {Content="Miejsce",ToolTip="Ile miejsca zajmuje Foldex i czyszczenie plików pomocniczych"};
        przycisk.Click+=(s,e)=>OtworzMiejsceAplikacji();
        pasek.Children.Insert(pasek.Children.IndexOf(wyglad)+1,przycisk);
    }
    void OtworzMiejsceAplikacji(){
        if(oknoMiejsca!=null){oknoMiejsca.Activate();return;}
        var okno=new Window {Owner=Okno,Title="Miejsce zajmowane przez Foldex",Width=640,Height=620,MinWidth=480,MinHeight=420,Background=Program.Kolor("#2C2219"),Foreground=Brushes.White,WindowStartupLocation=Program.Wysrodkuj,Left=Program.StartX,Top=Program.StartY};okno.Resources=Program.Zasoby;
        oknoMiejsca=okno;okno.Closed+=(s,e)=>oknoMiejsca=null;
        var panel=new StackPanel {Margin=new Thickness(24)};
        okno.Content=new ScrollViewer {Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        panel.Children.Add(Program.Tekst("Ile miejsca zajmuje Foldex",23,"#F9F7F3"));
        panel.Children.Add(Program.Tekst("Po pierwszym skanie wyniki i skróty są zapisywane lokalnie. Czyszczenie pamięci podręcznej nie usuwa wyników skanu ani plików źródłowych.",13,"#C3B8A7"));
        var lista=new StackPanel {Margin=new Thickness(0,12,0,12)};panel.Children.Add(lista);
        var przyciski=new WrapPanel();panel.Children.Add(przyciski);
        var stanOkna=Program.Tekst("Liczenie…",12,"#C3B49E");panel.Children.Add(stanOkna);
        var ostatnie=new List<PozycjaMiejsca>();
        Func<string,string> rozmiar=klucz=>{var pozycja=ostatnie.FirstOrDefault(p=>p.Klucz==klucz);return pozycja==null?"—":MiejsceAplikacji.Opis(pozycja);};
        Button zwin=null,hashe=null;
        Action<string> odswiez=async komunikat=>{
            stanOkna.Text=komunikat??"Liczenie…";
            try{
                string katalog=Program.Katalog,indeks=Program.Indeks,plikIndeksu=Program.PlikIndeksu??indeks;
                var pozycje=await Task.Run(()=>MiejsceAplikacji.Policz(katalog,indeks,plikIndeksu));
                ostatnie=pozycje;lista.Children.Clear();
                foreach(var pozycja in pozycje){
                    var wiersz=new Grid {Margin=new Thickness(0,6,0,6)};
                    wiersz.ColumnDefinitions.Add(new ColumnDefinition());wiersz.ColumnDefinitions.Add(new ColumnDefinition {Width=GridLength.Auto});
                    var opis=new StackPanel();
                    opis.Children.Add(Program.Tekst(pozycja.Nazwa,14,pozycja.Klucz=="razem"?"#F9F7F3":"#EDE7DD"));
                    opis.Children.Add(Program.Tekst(pozycja.Opis,11,"#AC9D88"));
                    var wartosc=Program.Tekst(MiejsceAplikacji.Opis(pozycja),14,"#F9F7F3");
                    wartosc.TextWrapping=TextWrapping.NoWrap;wartosc.Margin=new Thickness(16,4,0,4);wartosc.HorizontalAlignment=HorizontalAlignment.Right;
                    Grid.SetColumn(wartosc,1);wiersz.Children.Add(opis);wiersz.Children.Add(wartosc);lista.Children.Add(wiersz);
                }
                if(komunikat==null)stanOkna.Text=zajety?"Trwa skan — zwijanie dziennika i czyszczenie pamięci hashy będą dostępne po jego zakończeniu.":"Każde czyszczenie wymaga potwierdzenia.";
                zwin.IsEnabled=!zajety&&!Program.BezPlikowRoboczych;hashe.IsEnabled=!zajety&&!Program.BezPlikowRoboczych;
            }catch(Exception blad){stanOkna.Text=blad.Message;}
        };
        zwin=Program.Przycisk("Zwiń dziennik indeksu",async()=>{
            if(zajety)return;
            if(MessageBox.Show(okno,"Zwinąć dziennik indeksu ("+rozmiar("dziennik")+")?\n\nZmiany z dziennika trafią do indeksu, a plik -wal zostanie skrócony do zera. Nic nie zostanie utracone.","Zwiń dziennik indeksu",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
            try{string indeks=Program.Indeks;bool zwiniety=await Task.Run(()=>MiejsceAplikacji.ZwinDziennikIndeksu(indeks));odswiez(zwiniety?"Dziennik indeksu zwinięty.":"Indeks był w użyciu — spróbuj ponownie za chwilę.");}
            catch(Exception blad){stanOkna.Text=blad.Message;}
        });
        var miniatury=Program.Przycisk("Wyczyść miniatury",async()=>{
            if(MessageBox.Show(okno,"Usunąć zapisane miniatury zdjęć ("+rozmiar("miniatury")+")?\n\nOdtworzą się same przy przeglądaniu folderów. Twoje zdjęcia nie są usuwane.","Wyczyść miniatury",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
            try{string katalog=Program.Katalog;var wynik=await Task.Run(()=>MiejsceAplikacji.WyczyscMiniatury(katalog));Kafelki.ZapomnijLicznikMiniatur();odswiez("Usunięto "+wynik.Pliki.ToString("N0")+" plików miniatur ("+Program.Rozmiar(wynik.Bajty)+").");}
            catch(Exception blad){stanOkna.Text=blad.Message;}
        });
        hashe=Program.Przycisk("Wyczyść pamięć hashy",async()=>{
            if(zajety)return;
            if(MessageBox.Show(okno,"Usunąć pamięć hashy ("+rozmiar("hashe")+")?\n\nWyniki w indeksie zostają, ale następny skan policzy skróty plików od nowa i potrwa dłużej.","Wyczyść pamięć hashy",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return;
            try{string katalog=Program.Katalog;var wynik=await Task.Run(()=>MiejsceAplikacji.WyczyscPamiecHashy(katalog));odswiez("Usunięto pamięć hashy ("+Program.Rozmiar(wynik.Bajty)+").");}
            catch(Exception blad){stanOkna.Text=blad.Message;}
        });
        przyciski.Children.Add(zwin);przyciski.Children.Add(miniatury);przyciski.Children.Add(hashe);przyciski.Children.Add(Program.Przycisk("Odśwież",()=>odswiez(null)));
        okno.Show();odswiez(null);
    }
}
}
