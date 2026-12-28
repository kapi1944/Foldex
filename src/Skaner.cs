using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Foldex {
public static partial class Skaner {
    internal static long LiczbaHashowan;
    internal static long LiczbaSkanow;
    internal static long BajtyHashowania;
    [StructLayout(LayoutKind.Sequential)] struct IdPliku {public ulong Wolumin;public ulong Dolna;public ulong Gorna;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern SafeFileHandle CreateFile(string nazwa,uint dostep,uint wspoldzielenie,IntPtr zabezpieczenia,uint utworzenie,uint flagi,IntPtr szablon);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetFileInformationByHandleEx(SafeFileHandle uchwyt,int klasa,out IdPliku dane,uint rozmiar);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll",SetLastError=true)] static extern SafeWaitHandle OpenThread(uint dostep,bool dziedzicz,uint id);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool CancelSynchronousIo(SafeWaitHandle watek);


    // Anulowanie przerywa też synchroniczną operację wejścia-wyjścia, w której wątek skanu czeka na Windows
    // (otwarcie lub odczyt pliku zablokowanego przez inny program, antywirus albo sterownik).
    // Bez tego token jest sprawdzany dopiero po powrocie z wywołania systemowego, które może nie wrócić.
    // Przerywane są wyłącznie operacje na plikach użytkownika oznaczone przez WPlikach, nigdy zapis baz SQLite.
    internal sealed class PrzerwanieIo : IDisposable {
        [ThreadStatic] static PrzerwanieIo biezace;
        readonly object blokada=new object();SafeWaitHandle watek;Timer ponawianie;CancellationTokenRegistration rejestracja;bool wPlikach;
        internal static void Pliki(bool wlacz){var b=biezace;if(b!=null)lock(b.blokada)b.wPlikach=wlacz;}
        public PrzerwanieIo(CancellationToken token){
            if(!token.CanBeCanceled)return;biezace=this;
            watek=OpenThread(0x0001,false,GetCurrentThreadId()); // THREAD_TERMINATE wymagane przez CancelSynchronousIo
            if(watek.IsInvalid){watek.Dispose();watek=null;return;}
            rejestracja=token.Register(()=>{lock(blokada){if(watek!=null&&ponawianie==null)ponawianie=new Timer(_=>Przerwij(),null,0,500);}});
        }
        // Ponawiamy co 500 ms: po przerwaniu jednej operacji wątek może wejść w kolejną, zanim sprawdzi token.
        void Przerwij(){lock(blokada){if(watek!=null&&wPlikach)CancelSynchronousIo(watek);}}
        public void Dispose(){if(biezace==this)biezace=null;rejestracja.Dispose();lock(blokada){if(ponawianie!=null)ponawianie.Dispose();ponawianie=null;if(watek!=null)watek.Dispose();watek=null;}}
    }
    static T WPlikach<T>(Func<T> operacja){PrzerwanieIo.Pliki(true);try{return operacja();}finally{PrzerwanieIo.Pliki(false);}}
    // Lekki skan: odczyt folderu przez FindFirstFileEx (bez krótkich nazw 8.3, większe porcje z dysku),
    // wątek skanu z obniżonym priorytetem i niski priorytet wejścia/wyjścia przy czytaniu treści plików.
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct DaneWyszukiwania {
        public uint Atrybuty;public uint UtworzenieNiski,UtworzenieWysoki,DostepNiski,DostepWysoki,ZapisNiski,ZapisWysoki;public uint RozmiarWysoki,RozmiarNiski,Zarezerwowane0,Zarezerwowane1;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string Nazwa;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=14)] public string NazwaKrotka;}
    sealed class UchwytWyszukiwania:SafeHandleZeroOrMinusOneIsInvalid {
        public UchwytWyszukiwania():base(true){}
        [DllImport("kernel32.dll")] static extern bool FindClose(IntPtr uchwyt);
        protected override bool ReleaseHandle(){return FindClose(handle);}
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern UchwytWyszukiwania FindFirstFileExW(string wzorzec,int poziom,out DaneWyszukiwania dane,int filtr,IntPtr zarezerwowane,int flagi);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool FindNextFileW(UchwytWyszukiwania uchwyt,out DaneWyszukiwania dane);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool SetFileInformationByHandle(SafeFileHandle uchwyt,int klasa,ref int priorytet,uint rozmiar);
    internal struct WpisFolderu {public string Nazwa,Sciezka;public int Atrybuty;public long Rozmiar;public DateTime ZapisUtc;
        public bool JestFolderem{get{return (Atrybuty&(int)FileAttributes.Directory)!=0;}}}
    // Bezpośrednie elementy folderu w jednym przebiegu systemowego wyszukiwania; te same dane, które DirectoryInfo bierze z FindFirstFile.
    internal static List<WpisFolderu> WpisyFolderu(string sciezka,CancellationToken token=default(CancellationToken)){
        string katalog=sciezka.EndsWith("\\")?sciezka:sciezka+"\\";
        // Przedrostek \\?\ tylko we wzorcu wyszukiwania; zapisywane ścieżki zostają zwykłe (C:\…), bo reszta aplikacji wymaga takiej postaci.
        string wzorzec=(katalog.Length>=248&&!katalog.StartsWith(@"\\?\")?@"\\?\"+katalog:katalog)+"*";
        if(katalog.StartsWith(@"\\?\"))katalog=katalog.Substring(4);
        var wynik=new List<WpisFolderu>();DaneWyszukiwania dane;
        using(var uchwyt=FindFirstFileExW(wzorzec,1,out dane,0,IntPtr.Zero,2)){ // FindExInfoBasic, FIND_FIRST_EX_LARGE_FETCH
            if(uchwyt.IsInvalid){int kod=Marshal.GetLastWin32Error();if(kod==2||kod==18)return wynik;throw BladWyszukiwania(kod,sciezka);}
            do{
                token.ThrowIfCancellationRequested();
                if(dane.Nazwa=="."||dane.Nazwa=="..")continue;
                wynik.Add(new WpisFolderu {Nazwa=dane.Nazwa,Sciezka=katalog+dane.Nazwa,Atrybuty=(int)dane.Atrybuty,Rozmiar=((long)dane.RozmiarWysoki<<32)|dane.RozmiarNiski,
                    ZapisUtc=DateTime.FromFileTimeUtc(((long)dane.ZapisWysoki<<32)|dane.ZapisNiski)});
            }while(FindNextFileW(uchwyt,out dane));
            int koniec=Marshal.GetLastWin32Error();if(koniec!=18)throw BladWyszukiwania(koniec,sciezka);
        }
        return wynik;
    }
    static Exception BladWyszukiwania(int kod,string sciezka){
        string opis=new System.ComponentModel.Win32Exception(kod).Message;
        if(kod==5)return new UnauthorizedAccessException("Odmowa dostępu do ścieżki „"+sciezka+"”. "+opis);
        if(kod==3)return new DirectoryNotFoundException("Nie znaleziono ścieżki „"+sciezka+"”. "+opis);
        return new IOException(opis+" ("+sciezka+")");
    }
    internal static long LiczbaNiskichOdczytow;
    // Odczyt treści pliku z niskim priorytetem: inne programy dostają dysk pierwsze, a bez konkurencji skan czyta pełną prędkością.
    static void NiskiPriorytetOdczytu(FileStream plik){
        int niski=1; // IoPriorityHintLow
        try{if(SetFileInformationByHandle(plik.SafeFileHandle,12,ref niski,4))Interlocked.Increment(ref LiczbaNiskichOdczytow);}catch(EntryPointNotFoundException){}
    }
    // Jedno źródło prawdy dla skanu, odświeżania folderu (F5) i wyszukiwania: foldery systemowe, typy plików i sygnały nazw folderów.
    // Atrybuty pomijane przy skanie i odświeżaniu: dowiązanie (0x400), offline (0x1000), brak lokalnych danych (0x40000, 0x400000).
    internal const int AtrybutyPomijane=0x400|0x1000|0x40000|0x400000;
    internal static readonly string[] NazwyTypow={"filmy","zdjecia","dokumenty","archiwa","inne"};
    static readonly Regex WzorzecSygnalu=new Regex("zgr|zrzut|backup|kopia|zapasow|stare|archiw|dcim|camera|pobrane|downloads|dysk_[kwy]|tymczas",RegexOptions.IgnoreCase);
    internal static bool SygnalNazwy(string nazwa){return WzorzecSygnalu.IsMatch(nazwa??"");}
    internal static int IndeksTypu(string nazwaPliku){int typ;return Typy.TryGetValue(Path.GetExtension(nazwaPliku??"").TrimStart('.'),out typ)?typ:4;}
    internal static string NazwaTypu(string nazwaPliku){return NazwyTypow[IndeksTypu(nazwaPliku)];}
    internal static readonly HashSet<string> Systemowe=new HashSet<string>(new[]{"windows","programdata","appdata","recovery","system volume information","$recycle.bin","$windows.~ws","$windows.~bt","$getcurrent","esd","perflogs","msocache","config.msi"},StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string,int> Typy=ZbudujTypy();
    static Dictionary<string,int> ZbudujTypy(){var typy=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);string[] listy={"mp4 mov avi mkv mts m2ts mpg mpeg m4v webm 3gp wmv vob ts insv","jpg jpeg png heic heif gif webp bmp tif tiff raw arw cr2 cr3 nef dng raf rw2","pdf doc docx odt txt rtf xls xlsx ods csv ppt pptx odp md pages numbers epub","zip rar 7z tar gz bz2 xz tgz iso img"};for(int i=0;i<4;i++)foreach(string rozszerzenie in listy[i].Split(' '))typy[rozszerzenie]=i;return typy;}
    sealed class StanFolderu {public string Sciezka,Rodzic;public long Rozmiar,Pliki,Podfoldery,Duplikaty;public double Zmiana;public long[] Typy=new long[5];public bool Systemowy;public string Uwagi="";}
    // Foldery wyłączone przez użytkownika (z podfolderami): pełne ścieżki bez końcowego "\", bez korzeni dysków.
    internal static List<string> Wykluczenia(IEnumerable<string> ustawienia){
        var wynik=new List<string>();if(ustawienia==null)return wynik;
        foreach(string wpis in ustawienia.ToArray()){if(String.IsNullOrWhiteSpace(wpis))continue;try{string pelna=Path.GetFullPath(wpis.Trim()).TrimEnd('\\');if(pelna.Length>3&&Regex.IsMatch(pelna,@"^[a-zA-Z]:\\")&&!wynik.Contains(pelna,StringComparer.OrdinalIgnoreCase))wynik.Add(pelna);}catch(ArgumentException){}catch(NotSupportedException){}catch(PathTooLongException){}}
        return wynik;
    }
    internal static bool WZakresie(string sciezka,string korzen){return sciezka.Equals(korzen,StringComparison.OrdinalIgnoreCase)||sciezka.StartsWith(korzen.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase);}
    static readonly string[] KatalogiProgramow=new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86}
        .Select(p=>Environment.GetFolderPath(p)).Where(p=>!String.IsNullOrEmpty(p)).ToArray();
    internal static bool PomijanyFolder(string sciezka,string nazwa){
        return Systemowe.Contains(nazwa)||KatalogiProgramow.Contains(sciezka,StringComparer.OrdinalIgnoreCase);
    }
    internal static bool CzySystemowy(string sciezka){return KatalogiProgramow.Any(p=>WZakresie(sciezka,p))||sciezka.Split('\\').Any(nazwa=>Systemowe.Contains(nazwa));}
    // Filtr skanu liczy nazwy systemowe od wybranego folderu: nazwa nad nim (np. AppData w ścieżce profilu) nie wyłącza jego plików.
    // Plik spoza tego zakresu został już oceniony przy skanie jego własnego folderu, więc tu nie jest pomijany.
    // Oznaczenie systemowe folderów nadal dziedziczy się z przodków (CzySystemowy).
    internal static bool CzySystemowyWZakresie(string sciezka,string korzen){
        if(KatalogiProgramow.Any(p=>WZakresie(sciezka,p)))return true;
        if(!WZakresie(sciezka,korzen))return false;
        return sciezka.Substring(korzen.TrimEnd('\\').Length).Split('\\').Any(nazwa=>Systemowe.Contains(nazwa));
    }
    internal static string[] Tozsamosc(string sciezka){using(var uchwyt=CreateFile(sciezka,0,7,IntPtr.Zero,3,0x02200000,IntPtr.Zero)){IdPliku dane;if(uchwyt.IsInvalid||!GetFileInformationByHandleEx(uchwyt,18,out dane,24))return new[]{"0","0"};BigInteger ident=((BigInteger)dane.Gorna<<64)+dane.Dolna;return new[]{dane.Wolumin.ToString(CultureInfo.InvariantCulture),ident.ToString(CultureInfo.InvariantCulture)};}}
    // SHA256Cng: systemowa implementacja Windows (CNG), przyspieszana sprzętowo; wynik identyczny z SHA256Managed.
    internal static string ObliczSkrot(string sciezka,CancellationToken token){LiczbaHashowan++;if(!Regex.IsMatch(sciezka,@"^[a-zA-Z]:\\"))throw new IOException("Wymagana jest lokalna ścieżka pliku.");using(var skrot=new SHA256Cng())using(var plik=new FileStream(sciezka,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,1024*1024,FileOptions.SequentialScan)){NiskiPriorytetOdczytu(plik);byte[] bufor=new byte[1024*1024];int odczyt;while((odczyt=plik.Read(bufor,0,bufor.Length))>0){token.ThrowIfCancellationRequested();skrot.TransformBlock(bufor,0,odczyt,null,0);Interlocked.Add(ref BajtyHashowania,odczyt);}skrot.TransformFinalBlock(new byte[0],0,0);return BitConverter.ToString(skrot.Hash).Replace("-","").ToLowerInvariant();}}
    internal static long LiczbaProbek;
    const int RozmiarProbki=1024*1024;
    // Mały plik jest w próbce w całości, więc jego próbka to już pełny SHA-256 i druga faza nie musi go czytać ponownie.
    internal static bool ProbkaToCalyPlik(long rozmiar){return rozmiar<=3L*RozmiarProbki;}
    // Tylko testy: wyłącza przejmowanie SHA-256 z próbki, żeby sprawdzać pełną ścieżkę hashowania na małych plikach.
    internal static bool SkrotZProbki=true;
    // Szybki odcisk pliku: małe pliki (do 3 MB) w całości, większe przez trzy bloki po 1 MB (początek, środek, koniec).
    // Różna próbka dowodzi różnej zawartości bez czytania całego pliku; zgodna próbka tylko kwalifikuje do pełnego SHA-256.
    internal static string ObliczProbke(string sciezka,long rozmiar,CancellationToken token){
        Interlocked.Increment(ref LiczbaProbek);
        if(!Regex.IsMatch(sciezka,@"^[a-zA-Z]:\\"))throw new IOException("Wymagana jest lokalna ścieżka pliku.");
        bool wCalosci=ProbkaToCalyPlik(rozmiar);long[] pozycje=wCalosci?new[]{0L}:new[]{0L,(rozmiar-RozmiarProbki)/2,rozmiar-RozmiarProbki};
        using(var skrot=new SHA256Cng())using(var plik=new FileStream(sciezka,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,1,FileOptions.None)){
            if(plik.Length!=rozmiar)throw new IOException("Rozmiar pliku zmienił się podczas odczytu próbki.");
            NiskiPriorytetOdczytu(plik);
            byte[] bufor=new byte[(int)Math.Min(rozmiar,RozmiarProbki)];
            foreach(long pozycja in pozycje){token.ThrowIfCancellationRequested();plik.Seek(pozycja,SeekOrigin.Begin);long doOdczytu=wCalosci?rozmiar:RozmiarProbki;
                while(doOdczytu>0){token.ThrowIfCancellationRequested();int odczyt=plik.Read(bufor,0,(int)Math.Min(bufor.Length,doOdczytu));if(odczyt<=0)throw new IOException("Nieoczekiwany koniec pliku podczas odczytu próbki.");skrot.TransformBlock(bufor,0,odczyt,null,0);Interlocked.Add(ref BajtyHashowania,odczyt);doOdczytu-=odczyt;}}
            skrot.TransformFinalBlock(new byte[0],0,0);return BitConverter.ToString(skrot.Hash).Replace("-","").ToLowerInvariant();}
    }
    static void Zdarzenie(Baza baza,string sciezka,string rodzaj,string opis){baza.Wykonaj("INSERT INTO zdarzenia VALUES(?,?,?)",sciezka,rodzaj,opis);}
    // Skan działa na wątku o obniżonym priorytecie: okno aplikacji i inne programy pozostają płynne,
    // a gdy procesor jest wolny, skan dostaje go w całości. Poprzedni priorytet wątku wraca po skanie.
    public static string Skanuj(string podanyKorzen,bool hashe,CancellationToken token,Action<string> postep,List<string> poprzednie=null,bool ostatniZakres=true,Action<string> prosto=null){
        var watek=Thread.CurrentThread;var poprzedni=watek.Priority;
        try{if(poprzedni>ThreadPriority.BelowNormal)watek.Priority=ThreadPriority.BelowNormal;return SkanujZakres(podanyKorzen,hashe,token,postep,poprzednie,ostatniZakres,prosto);}
        finally{watek.Priority=poprzedni;}
    }
    // Dysk sieciowy i litera utworzona poleceniem subst nie mają identyfikatora woluminu.
    static OdmowaSkanu BrakNosnika(string korzen){
        var rodzaj=new DriveInfo(Path.GetPathRoot(korzen)).DriveType;
        return new OdmowaSkanu(rodzaj==DriveType.Network
                ?"To dysk sieciowy (udostępniony folder). Foldex skanuje tylko dyski podłączone do tego komputera. Aby sprawdzić te pliki, uruchom Foldex na komputerze, na którym leżą."
                :"Foldex nie rozpoznał tego dysku. Skanuje tylko zwykłe dyski i pendrive’y, a nie dodatkowe litery prowadzące do folderów. Wybierz folder pod jego właściwą literą.",
            "Nie można rozpoznać nośnika: Windows nie podał identyfikatora woluminu dla "+Path.GetPathRoot(korzen)+" (typ dysku: "+rodzaj+"). Tak jest dla udziałów sieciowych i liter utworzonych poleceniem subst. Bez identyfikatora Foldex nie odróżni nośników i mógłby uznać ten sam plik za kopię.");
    }
    static string SkanujZakres(string podanyKorzen,bool hashe,CancellationToken token,Action<string> postep,List<string> poprzednie,bool ostatniZakres,Action<string> prosto){
        Interlocked.Increment(ref LiczbaSkanow);
        string korzen=Path.GetFullPath(podanyKorzen);if(!Regex.IsMatch(korzen,@"^[a-zA-Z]:\\"))throw new OdmowaSkanu(@"Wybierz folder na dysku, np. D:\Zdjęcia.","Obsługiwane są lokalne ścieżki dysków Windows zaczynające się od litery. Adresy sieciowe (\\\\komputer\\folder) nie są obsługiwane.");if(korzen.Length>3)korzen=korzen.TrimEnd('\\');if(!Directory.Exists(korzen))throw new OdmowaSkanu("Nie znaleziono folderu. Sprawdź, czy dysk jest podłączony i czy folder nie został przeniesiony lub usunięty.","Folder nie istnieje lub dysk jest niedostępny.");
        if(WZakresie(korzen,Program.Katalog.TrimEnd('\\'))||(!String.IsNullOrEmpty(Program.KatalogAudytu)&&WZakresie(korzen,Program.KatalogAudytu.TrimEnd('\\'))))throw new OdmowaSkanu("To folder samego programu Foldex, dlatego jest pomijany. Wybierz inny folder.","Katalog aplikacji i wyników audytu jest wyłączony, aby nie indeksować własnej bazy.");
        if(((int)File.GetAttributes(korzen)&AtrybutyPomijane)!=0)throw new OdmowaSkanu("Ten folder to skrót do innego miejsca albo jego pliki są tylko w chmurze. Wybierz właściwy folder na dysku lub najpierw pobierz pliki.","Foldex nie skanuje dowiązań (junction, symlink) ani folderów wymagających pobrania z chmury (atrybuty offline lub recall).");
        var wykluczone=Wykluczenia(Kafelki.Ustawienia.WykluczeniaSkanu);
        if(wykluczone.Any(w=>WZakresie(korzen,w)))throw new OdmowaSkanu("Ten folder jest na liście wyjątków. Usuń go z wyjątków, jeśli chcesz go przeskanować.","Folder lub jego folder nadrzędny jest wyłączony ze skanowania w bieżącym profilu.");
        token.ThrowIfCancellationRequested();
        string wolumin=Nosniki.Id(korzen);
        if(wolumin=="")throw BrakNosnika(korzen);
        if(!Nosniki.Dostepny(korzen))throw new OdmowaSkanu("Pod tą literą jest teraz inny dysk niż przy poprzednim skanie. Podłącz poprzedni dysk.","Identyfikator woluminu "+Path.GetPathRoot(korzen)+" różni się od zapisanego w indeksie.");
        Nosniki.SprawdzDostep(korzen);
        Program.ZapewnijZapis();
        long licznik=0,hashowane=0,bledyHasha=0;int pominiete=0,niedostepne=0;var foldery=new Dictionary<string,StanFolderu>(StringComparer.OrdinalIgnoreCase);var stos=new Stack<string>();stos.Push(korzen);
        using(var przerwanie=new PrzerwanieIo(token))
        using(var baza=new Baza(Program.Indeks,true)){
            string poprzednieZakresy=ZakresSkanu.WSciezkach(baza,poprzednie??new List<string>(),"p.sciezka");
            string odczyt="(n.sciezka IS NOT NULL OR ("+poprzednieZakresy+" AND NOT "+ZakresSkanu.WSciezkach(baza,wykluczone,"p.sciezka")+"))";
            bool naDysku=!Baza.WPamieci(Program.Indeks);if(naDysku){baza.Wykonaj("PRAGMA journal_mode=WAL");baza.Wykonaj("PRAGMA journal_size_limit="+LimitDziennika);}baza.Wykonaj("CREATE TEMP TABLE nowe_pliki(sciezka TEXT COLLATE NOCASE PRIMARY KEY,folder TEXT,rozmiar INTEGER,zmiana REAL,typ TEXT,atrybuty INTEGER,data INTEGER)");
            baza.Wykonaj("BEGIN IMMEDIATE");bool zatwierdzone=false;
            try {
                baza.UstawAnulowanie(token);
                // Zdarzenia zakresu są odtwarzane przez ten skan; stare nie mogą dalej chronić rekordów przed usunięciem ani rosnąć w nieskończoność.
                baza.Wykonaj("DELETE FROM zdarzenia WHERE rodzaj IN('blad_odczytu_folderu','pominiety_link_lub_chmura','niskopriorytetowy_pominiety','blad_hash') AND (sciezka=? COLLATE NOCASE OR (sciezka>? COLLATE NOCASE AND sciezka<? COLLATE NOCASE))",korzen,Program.ZakresOd(korzen),Program.ZakresDo(korzen));
                var pomiar=new PomiarSkanu();
                while(stos.Count>0){token.ThrowIfCancellationRequested();string sciezka=stos.Pop();var katalog=new DirectoryInfo(sciezka);string rodzic=sciezka.Equals(korzen,StringComparison.OrdinalIgnoreCase)?Path.GetDirectoryName(sciezka.TrimEnd('\\')):katalog.Parent.FullName;if(rodzic!=null&&rodzic.EndsWith(":"))rodzic+="\\";if(sciezka.Length==3)rodzic=null;
                    var stan=new StanFolderu {Sciezka=sciezka,Rodzic=rodzic,Zmiana=(katalog.LastWriteTimeUtc-Program.Epoka).TotalSeconds,Systemowy=CzySystemowy(sciezka)};foldery[sciezka]=stan;
                    List<WpisFolderu> wpisy;
                    try{
                        if(((int)File.GetAttributes(sciezka)&AtrybutyPomijane)!=0)throw new IOException("Folder zmienił się w czasie skanu.");
                        wpisy=WPlikach(()=>WpisyFolderu(sciezka,token));}catch(Exception blad){if(sciezka.Equals(korzen,StringComparison.OrdinalIgnoreCase))throw new OdmowaSkanu("Nie udało się otworzyć folderu. Poprzednie wyniki zostały zachowane.","Niepełny odczyt "+sciezka+". Poprzedni indeks tego zakresu zachowano. "+blad.Message,blad);Zdarzenie(baza,sciezka,"blad_odczytu_folderu",blad.Message);stan.Uwagi="Folder niedostępny przy skanie — zachowano poprzednie dane";niedostepne++;continue;}
                    foreach(var wpis in wpisy){token.ThrowIfCancellationRequested();int atrybuty=wpis.Atrybuty;bool jestFolder=wpis.JestFolderem;
                        if((atrybuty&AtrybutyPomijane)!=0){Zdarzenie(baza,wpis.Sciezka,"pominiety_link_lub_chmura","Skan aplikacji: bez przechodzenia przez linki i bez pobierania plików offline.");pominiete++;continue;}
                        if(jestFolder&&wykluczone.Any(w=>wpis.Sciezka.Equals(w,StringComparison.OrdinalIgnoreCase))){
                            Zdarzenie(baza,wpis.Sciezka,"niskopriorytetowy_pominiety","Wykluczenie profilu — zachowano wcześniejszy wynik.");
                            pominiete++;continue;
                        }
                        if(jestFolder){if(PomijanyFolder(wpis.Sciezka,wpis.Nazwa)||wpis.Sciezka.Equals(Program.Katalog.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase)||wpis.Sciezka.Equals(Program.KatalogAudytu.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase)){
                                Zdarzenie(baza,wpis.Sciezka,"niskopriorytetowy_pominiety","Skan aplikacji: zakres niskopriorytetowy.");pominiete++;continue;}
                            stos.Push(wpis.Sciezka);continue;}
                        long rozmiar=wpis.Rozmiar;DateTime data=wpis.ZapisUtc;double zmiana=(data-Program.Epoka).TotalSeconds;int typ=IndeksTypu(wpis.Nazwa);string nazwaTypu=NazwyTypow[typ];
                        baza.Wykonaj("INSERT INTO nowe_pliki VALUES(?,?,?,?,?,?,?)",wpis.Sciezka,sciezka,rozmiar,zmiana,nazwaTypu,atrybuty,data.Ticks);stan.Rozmiar+=rozmiar;stan.Pliki++;stan.Typy[typ]+=rozmiar;stan.Zmiana=Math.Max(stan.Zmiana,zmiana);licznik++;
                        if(licznik%1000==0)postep(korzen+" • odczytano "+licznik.ToString("N0")+" plików");
                    }
                }
                pomiar.Zakoncz("spis");
                postep(korzen+" • zapisuję wyniki");
                token.ThrowIfCancellationRequested();
                // Zastępujemy wyłącznie rekordy własnego indeksu, nigdy pliki na dyskach.
                baza.Wykonaj("DELETE FROM pliki WHERE (sciezka=? COLLATE NOCASE OR (sciezka>? COLLATE NOCASE AND sciezka<? COLLATE NOCASE)) AND sciezka NOT IN(SELECT sciezka FROM nowe_pliki) AND NOT EXISTS(SELECT 1 FROM zdarzenia z WHERE z.rodzaj IN ('niskopriorytetowy_pominiety','pominiety_link_lub_chmura','blad_odczytu_folderu') AND (pliki.sciezka=z.sciezka COLLATE NOCASE OR substr(pliki.sciezka,1,length(z.sciezka)+1)=z.sciezka||char(92)))",korzen,Program.ZakresOd(korzen),Program.ZakresDo(korzen));
                baza.Wykonaj("UPDATE pliki SET sha256=NULL,probka=NULL,urzadzenie='0',tozsamosc='0' WHERE id IN(SELECT p.id FROM nowe_pliki n JOIN pliki p ON p.sciezka=n.sciezka WHERE n.rozmiar IS NOT p.rozmiar OR n.zmiana IS NOT p.zmiana)");
                // Jedno polecenie upsert (SQLite >= 3.24) zamiast INSERT OR IGNORE i UPDATE z pięcioma podzapytaniami na wiersz.
                if(UzyjUpsert(baza))baza.Wykonaj("INSERT INTO pliki(sciezka,folder,rozmiar,zmiana,typ,atrybuty,urzadzenie,tozsamosc) SELECT sciezka,folder,rozmiar,zmiana,typ,atrybuty,'0','0' FROM nowe_pliki WHERE 1 ON CONFLICT(sciezka) DO UPDATE SET folder=excluded.folder,rozmiar=excluded.rozmiar,zmiana=excluded.zmiana,typ=excluded.typ,atrybuty=excluded.atrybuty");
                else{
                    baza.Wykonaj("INSERT OR IGNORE INTO pliki(sciezka,folder,rozmiar,zmiana,typ,atrybuty,urzadzenie,tozsamosc) SELECT sciezka,folder,rozmiar,zmiana,typ,atrybuty,'0','0' FROM nowe_pliki");
                    baza.Wykonaj("UPDATE pliki SET folder=(SELECT folder FROM nowe_pliki n WHERE n.sciezka=pliki.sciezka),rozmiar=(SELECT rozmiar FROM nowe_pliki n WHERE n.sciezka=pliki.sciezka),zmiana=(SELECT zmiana FROM nowe_pliki n WHERE n.sciezka=pliki.sciezka),typ=(SELECT typ FROM nowe_pliki n WHERE n.sciezka=pliki.sciezka),atrybuty=(SELECT atrybuty FROM nowe_pliki n WHERE n.sciezka=pliki.sciezka) WHERE sciezka IN(SELECT sciezka FROM nowe_pliki)");
                }
                pomiar.Zakoncz("zapis");
                var filtr=new ZakresSkanu();
                if(hashe){
                    string porownanie=filtr.Widoczne(baza,"q.sciezka");
                    baza.Wykonaj("CREATE TEMP TABLE rozmiary_do_hash(rozmiar INTEGER PRIMARY KEY)");
                    baza.Wykonaj("INSERT OR IGNORE INTO rozmiary_do_hash SELECT p.rozmiar FROM pliki p JOIN nowe_pliki n ON p.sciezka=n.sciezka WHERE p.sha256 IS NULL AND p.rozmiar>0 AND EXISTS(SELECT 1 FROM pliki q WHERE q.rozmiar=p.rozmiar AND q.id<>p.id AND "+porownanie+")");
                    using(var pamiec=new PamiecHashy()){
                        postep(korzen+" • szukam podobnych plików");
                        long bajty=Interlocked.Read(ref BajtyHashowania);
                        UzupelnijHashe(baza,pamiec,korzen,odczyt,porownanie,false,token,postep,ref hashowane,ref bledyHasha);
                        pomiar.Zakoncz("probki",Interlocked.Read(ref BajtyHashowania)-bajty);
                        postep(korzen+" • sprawdzam, czy pliki są identyczne");
                        bajty=Interlocked.Read(ref BajtyHashowania);
                        UzupelnijHashe(baza,pamiec,korzen,odczyt,porownanie,true,token,postep,ref hashowane,ref bledyHasha);
                        pomiar.Zakoncz("sha256",Interlocked.Read(ref BajtyHashowania)-bajty);
                    }
                }
                postep(korzen+" • liczę rozmiary folderów i kopie");
                if(bledyHasha>0)foldery[korzen].Uwagi="Niepotwierdzone hashe: "+bledyHasha+". Szczegóły w zdarzeniach indeksu.";if(niedostepne>0)foldery[korzen].Uwagi=(foldery[korzen].Uwagi+" Niedostępne foldery: "+niedostepne+". Szczegóły w zdarzeniach indeksu.").Trim();
                UpewnijTozsamosci(baza,token,odczyt);pomiar.Zakoncz("tozsamosci");
                OdbudujFoldery(baza,foldery,korzen,(DateTime.UtcNow-Program.Epoka).TotalSeconds,token);pomiar.Zakoncz("foldery");
                if(ostatniZakres){
                    OdbudujDuplikaty(baza,filtr);pomiar.Zakoncz("duplikaty");
                    OdbudujOznaczeniaDuplikatow(baza);pomiar.Zakoncz("oznaczenia");
                }else{
                    // Po nieoczekiwanym zamknięciu ponowny start odbuduje tylko zestawienie SQL.
                    baza.Wykonaj("CREATE TABLE IF NOT EXISTS filtr_indeksu(klucz TEXT)");
                    baza.Wykonaj("DELETE FROM filtr_indeksu");
                }
                Nosniki.Zapisz(baza,korzen,wolumin,niedostepne>0||bledyHasha>0);
                baza.UstawAnulowanie(CancellationToken.None);token.ThrowIfCancellationRequested();baza.Wykonaj("COMMIT");zatwierdzone=true;pomiar.Zakoncz("zatwierdzenie");
                if(ostatniZakres)filtr.Ustaw();
                Nosniki.Wczytaj(baza);
                try{var dysk=new DriveInfo(Path.GetPathRoot(korzen));baza.Wykonaj("INSERT OR REPLACE INTO dyski VALUES(?,?,?,?)",dysk.Name,dysk.TotalSize,dysk.TotalSize-dysk.AvailableFreeSpace,dysk.AvailableFreeSpace);}catch(IOException){}
                try{baza.Wykonaj("DELETE FROM zdarzenia WHERE rodzaj='czas_skanu' AND sciezka=? COLLATE NOCASE",korzen);Zdarzenie(baza,korzen,"czas_skanu",pomiar.Opis());}catch(InvalidOperationException){}
                // Indeks w pamięci nie ma dziennika na dysku ani pliku pomiarów; czasy faz zostają w komunikacie i zdarzeniu.
                if(naDysku)ZwinDziennik(baza,korzen);pomiar.Zakoncz("porzadki");
                if(naDysku&&Program.TrybTestowy)ZapiszPomiar(korzen,licznik,hashowane,pomiar);
                if(prosto!=null)prosto(korzen+" • Gotowe. Sprawdzono plików: "+licznik.ToString("N0")+"."+
                    (niedostepne>0?" Nie udało się otworzyć folderów: "+niedostepne+" (zostały poprzednie wyniki).":"")+
                    (bledyHasha>0?" Nie udało się porównać plików: "+bledyHasha+" (mogły być otwarte lub zmienione).":""));
                return korzen+" • gotowe: "+licznik.ToString("N0")+" plików, "+hashowane.ToString("N0")+" nowych hashów, "+pominiete+" pominięć, "+bledyHasha+" błędów hashów, "+niedostepne+" niedostępnych folderów • czasy: "+pomiar.Opis();
            }catch(Exception blad){if(token.IsCancellationRequested&&!(blad is OperationCanceledException))throw new OperationCanceledException("Skan anulowany.",blad,token);throw;}
            finally{if(!zatwierdzone)try{baza.UstawAnulowanie(CancellationToken.None);baza.Wykonaj("ROLLBACK");}catch{} }
        }
    }
    // Upsert wymaga SQLite >= 3.24; starszy systemowy winsqlite3.dll dostaje dotychczasowe zapytania.
    internal static bool? WymusUpsert;
    static bool? obslugaUpsert;
    static bool UzyjUpsert(Baza baza){
        if(WymusUpsert.HasValue)return WymusUpsert.Value;
        if(!obslugaUpsert.HasValue){
            try{obslugaUpsert=WersjaCoNajmniej(Convert.ToString(baza.Wartosc("SELECT sqlite_version()")),3,24);}
            catch(InvalidOperationException){obslugaUpsert=false;}
        }
        return obslugaUpsert.Value;
    }
    internal static bool WersjaCoNajmniej(string wersja,int glowna,int poboczna){
        var czesci=(wersja??"").Split('.');int g,p;
        if(czesci.Length<2||!Int32.TryParse(czesci[0],out g)||!Int32.TryParse(czesci[1],out p))return false;
        return g>glowna||(g==glowna&&p>=poboczna);
    }
    // Dziennik WAL indeksu po skanie: limit rozmiaru i zwinięcie do zera, żeby nie zajmował miejsca na dysku.
    internal const long LimitDziennika=64L*1024*1024;
    internal static bool ZwinDziennik(Baza baza,string sciezka){
        try{
            var wynik=baza.Zapytaj("PRAGMA wal_checkpoint(TRUNCATE)");
            if(wynik.Count>0&&Convert.ToInt64(wynik[0][0])==0)return true;
            Zdarzenie(baza,sciezka,"dziennik_odlozony","Dziennik indeksu był w użyciu; zostanie zwinięty przy kolejnym skanie albo zamknięciu aplikacji.");
        }catch(InvalidOperationException){}
        return false;
    }
    // Czas faz skanu (milisekundy) i liczba bajtów odczytanych przy hashowaniu.
    internal sealed class PomiarSkanu {
        internal static readonly string[] Fazy={"spis","zapis","probki","sha256","tozsamosci","duplikaty","foldery","oznaczenia","zatwierdzenie","porzadki"};
        static readonly string[] Nazwy={"spis","zapis","próbki","SHA-256","tożsamości","duplikaty","foldery","oznaczenia","zatwierdzenie","porządki"};
        readonly Dictionary<string,long> czasy=new Dictionary<string,long>(),bajty=new Dictionary<string,long>();
        readonly Stopwatch faza=Stopwatch.StartNew(),calosc=Stopwatch.StartNew();
        public void Zakoncz(string nazwa){Zakoncz(nazwa,-1);}
        public void Zakoncz(string nazwa,long odczytane){czasy[nazwa]=faza.ElapsedMilliseconds;if(odczytane>=0)bajty[nazwa]=odczytane;faza.Restart();}
        public long Czas(string nazwa){long ms;return czasy.TryGetValue(nazwa,out ms)?ms:-1;}
        public long Bajty(string nazwa){long liczba;return bajty.TryGetValue(nazwa,out liczba)?liczba:-1;}
        public long Razem{get{return calosc.ElapsedMilliseconds;}}
        public string Opis(){
            var czesci=new List<string>();
            for(int i=0;i<Fazy.Length;i++){long ms=Czas(Fazy[i]);if(ms<0)continue;string tekst=Nazwy[i]+" "+CzasTekst(ms);long b=Bajty(Fazy[i]);if(b>0&&ms>=50)tekst+=" ("+PredkoscTekst(b,ms)+")";czesci.Add(tekst);}
            return String.Join(", ",czesci)+"; razem "+CzasTekst(Razem);
        }
        internal static string CzasTekst(long ms){if(ms<60000)return (ms/1000.0).ToString("0.0",CultureInfo.CurrentCulture)+" s";long sekundy=ms/1000;return (sekundy/60)+" min "+(sekundy%60)+" s";}
        internal static string PredkoscTekst(long bajty,long ms){double naSekunde=bajty*1000.0/Math.Max(1,ms);return naSekunde>=1024.0*1024*1024?(naSekunde/(1024.0*1024*1024)).ToString("0.0",CultureInfo.CurrentCulture)+" GB/s":(naSekunde/(1024.0*1024)).ToString("N0",CultureInfo.CurrentCulture)+" MB/s";}
    }
    // Linia pomiaru w dane\pomiary-skanu.csv katalogu aplikacji — do porównań przed i po zmianach. Błąd zapisu nie przerywa skanu.
    static void ZapiszPomiar(string korzen,long pliki,long hashowane,PomiarSkanu pomiar){
        try{
            string katalog=Path.GetFullPath(Program.Katalog).TrimEnd('\\')+"\\";
            string dane=Path.Combine(katalog,"dane"),sciezka=Path.GetFullPath(Path.Combine(dane,"pomiary-skanu.csv"));
            if(!sciezka.StartsWith(katalog,StringComparison.OrdinalIgnoreCase)||!Directory.Exists(dane))return;
            if((File.GetAttributes(dane)&FileAttributes.ReparsePoint)!=0||(File.Exists(sciezka)&&(File.GetAttributes(sciezka)&FileAttributes.ReparsePoint)!=0))return;
            var kolumny=new List<string>{DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ",CultureInfo.InvariantCulture),"\""+korzen.Replace("\"","\"\"")+"\"",pliki.ToString(CultureInfo.InvariantCulture),hashowane.ToString(CultureInfo.InvariantCulture)};
            foreach(string faza in PomiarSkanu.Fazy){long ms=pomiar.Czas(faza);kolumny.Add(ms<0?"":ms.ToString(CultureInfo.InvariantCulture));if(faza=="probki"||faza=="sha256"){long b=pomiar.Bajty(faza);kolumny.Add(b<0?"":b.ToString(CultureInfo.InvariantCulture));}}
            kolumny.Add(pomiar.Razem.ToString(CultureInfo.InvariantCulture));
            if(!File.Exists(sciezka)){
                var naglowek=new List<string>{"utc","zakres","pliki","nowe_hashe"};foreach(string faza in PomiarSkanu.Fazy){naglowek.Add(faza+"_ms");if(faza=="probki"||faza=="sha256")naglowek.Add(faza+"_bajty");}naglowek.Add("razem_ms");
                File.WriteAllText(sciezka,String.Join(";",naglowek)+Environment.NewLine,new System.Text.UTF8Encoding(true));
            }
            File.AppendAllText(sciezka,String.Join(";",kolumny)+Environment.NewLine,new System.Text.UTF8Encoding(false));
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    static void UzupelnijHashe(Baza baza,PamiecHashy pamiec,string korzen,string odczyt,string porownanie,bool pelny,CancellationToken token,Action<string> postep,ref long hashowane,ref long bledy){
        string filtr=pelny
            ?"p.sha256 IS NULL AND p.probka IS NOT NULL AND EXISTS(SELECT 1 FROM pliki q WHERE q.rozmiar=p.rozmiar AND q.probka=p.probka AND q.id<>p.id AND "+porownanie+")"
            :"p.probka IS NULL";
        // Kolejne partie idą po kluczu id bez ponownego sortowania pozostałych kandydatów.
        string sql="SELECT p.id,p.sciezka,p.rozmiar,p.zmiana,n.data,p.probka FROM pliki p NOT INDEXED LEFT JOIN nowe_pliki n ON n.sciezka=p.sciezka WHERE p.id>? AND "+odczyt+" AND p.rozmiar>0 AND p.rozmiar IN(SELECT rozmiar FROM rozmiary_do_hash) AND "+filtr+" ORDER BY p.id LIMIT 100";
        long ostatni=0,potwierdzone=0;
        while(true){
            token.ThrowIfCancellationRequested();
            var kandydaci=baza.Zapytaj(sql,ostatni);
            if(kandydaci.Count==0)return;
            foreach(var wiersz in kandydaci){
                token.ThrowIfCancellationRequested();
                ostatni=Convert.ToInt64(wiersz[0]);
                string sciezka=(string)wiersz[1];
                string skrot;
                string[] tozsamosc=null;
                bool obliczono;
                try{
                    Nosniki.SprawdzDostep(sciezka);
                    if(wiersz[4]==null){
                        if(CzySystemowyWZakresie(sciezka,korzen)||WZakresie(sciezka,Program.Katalog))continue;
                    }
                    var przed=WPlikach(()=>{var f=new FileInfo(sciezka);f.Refresh();return f;});
                    long rozmiar=przed.Length;
                    DateTime data=przed.LastWriteTimeUtc;
                    bool innaData=wiersz[4]!=null ? data.Ticks!=Convert.ToInt64(wiersz[4])
                        : Math.Abs((data-Program.Epoka).TotalSeconds-Convert.ToDouble(wiersz[3]))>0.001;
                    if(rozmiar!=Convert.ToInt64(wiersz[2])||innaData||((int)przed.Attributes&AtrybutyPomijane)!=0)
                        throw new IOException("Metadane zmieniły się lub plik wymaga pobrania — odśwież jego folder.");

                    skrot=pamiec.Pobierz(sciezka,rozmiar,data.Ticks,pelny);
                    if(skrot==null&&pelny&&SkrotZProbki&&wiersz[5]!=null&&ProbkaToCalyPlik(rozmiar))skrot=(string)wiersz[5]; // próbka całego małego pliku = jego SHA-256
                    obliczono=skrot==null;
                    if(obliczono)skrot=WPlikach(()=>pelny?ObliczSkrot(sciezka,token):ObliczProbke(sciezka,rozmiar,token));
                    var po=WPlikach(()=>{var f=new FileInfo(sciezka);f.Refresh();return f;});
                    if(po.Length!=rozmiar||po.LastWriteTimeUtc!=data)throw new IOException("Plik zmienił się podczas odczytu.");
                    if(obliczono)pamiec.Dodaj(sciezka,rozmiar,data.Ticks,pelny,skrot);
                    if(pelny)tozsamosc=WPlikach(()=>Tozsamosc(sciezka));
                }catch(OperationCanceledException){throw;}
                catch(Exception blad){if(token.IsCancellationRequested)throw new OperationCanceledException("Skan anulowany.",blad,token);bledy++;Zdarzenie(baza,sciezka,"blad_hash",blad.Message);continue;}
                if(pelny){
                    baza.Wykonaj("UPDATE pliki SET sha256=?,urzadzenie=?,tozsamosc=? WHERE id=?",skrot,tozsamosc[0],tozsamosc[1],ostatni);
                    if(obliczono)hashowane++;
                    potwierdzone++;
                    postep(korzen+" • porównane pliki: "+potwierdzone.ToString("N0"));
                }else{
                    baza.Wykonaj("UPDATE pliki SET probka=? WHERE id=?",skrot,ostatni);
                    if(++potwierdzone%100==0)postep(korzen+" • wstępnie sprawdzone pliki: "+potwierdzone.ToString("N0"));
                }
            }
        }
    }
    static void UpewnijTozsamosci(Baza baza,CancellationToken token,string odczyt){
        foreach(var r in baza.Zapytaj("SELECT p.id,p.sciezka,p.rozmiar,p.zmiana FROM pliki p LEFT JOIN nowe_pliki n ON n.sciezka=p.sciezka WHERE "+odczyt+" AND p.sha256 IS NOT NULL AND (p.urzadzenie='0' OR p.tozsamosc='0') AND EXISTS(SELECT 1 FROM pliki q WHERE q.rozmiar=p.rozmiar AND q.sha256=p.sha256 AND q.id<>p.id)")){
            token.ThrowIfCancellationRequested();string sciezka=(string)r[1];if(!Regex.IsMatch(sciezka,@"^[a-zA-Z]:\\"))continue;
            try{Nosniki.SprawdzDostep(sciezka);var plik=WPlikach(()=>{var f=new FileInfo(sciezka);f.Refresh();return f;});if(plik.Length!=Convert.ToInt64(r[2])||Math.Abs((plik.LastWriteTimeUtc-Program.Epoka).TotalSeconds-Convert.ToDouble(r[3]))>0.001||((int)plik.Attributes&AtrybutyPomijane)!=0)continue;var dane=WPlikach(()=>Tozsamosc(sciezka));baza.Wykonaj("UPDATE pliki SET urzadzenie=?,tozsamosc=? WHERE id=?",dane[0],dane[1],r[0]);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    internal static void OdbudujDuplikaty(Baza baza,ZakresSkanu filtr=null){
        if(filtr==null)filtr=new ZakresSkanu();
        filtr.Zapisz(baza);
        baza.Wykonaj("DELETE FROM lokalizacje_duplikatow");baza.Wykonaj("DELETE FROM grupy_duplikatow");
        string pewny="urzadzenie IS NOT NULL AND tozsamosc IS NOT NULL AND urzadzenie<>'0' AND tozsamosc<>'0'";
        string klucz="urzadzenie||':'||tozsamosc";
        string niezalezne="count(DISTINCT CASE WHEN "+pewny+" THEN "+klucz+" ELSE sciezka END)";
        string dostepne="count(DISTINCT CASE WHEN "+pewny+" AND "+filtr.Dostepne(baza,"sciezka")+" THEN "+klucz+" END)";
        baza.Wykonaj("INSERT INTO grupy_duplikatow(sha256,rozmiar,lokalizacje,niezalezne,zajete,potencjal,niepewne) "+
            "SELECT sha256,rozmiar,count(*),"+niezalezne+","+niezalezne+"*rozmiar,max(0,"+dostepne+"-1)*rozmiar,"+
            "sum(CASE WHEN "+pewny+" THEN 0 ELSE 1 END) FROM pliki WHERE sha256 IS NOT NULL AND "+filtr.Widoczne(baza,"sciezka")+
            " GROUP BY rozmiar,sha256 HAVING count(*)>1");
        baza.Wykonaj("INSERT INTO lokalizacje_duplikatow SELECT g.id,p.sciezka,p.folder FROM pliki p JOIN grupy_duplikatow g ON p.rozmiar=g.rozmiar AND p.sha256=g.sha256 WHERE "+filtr.Widoczne(baza,"p.sciezka"));
    }
    internal static void OdbudujOznaczeniaDuplikatow(Baza baza){
        var rodzice=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);var sumy=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        foreach(var r in baza.Zapytaj("SELECT sciezka,rodzic FROM widok_folderow")){rodzice[(string)r[0]]=Convert.ToString(r[1]);sumy[(string)r[0]]=0;}
        foreach(var r in baza.Zapytaj("SELECT l.folder,sum(g.rozmiar) FROM lokalizacje_duplikatow l JOIN grupy_duplikatow g ON l.grupa=g.id GROUP BY l.folder"))if(sumy.ContainsKey((string)r[0]))sumy[(string)r[0]]=Convert.ToInt64(r[1]);
        foreach(string sciezka in sumy.Keys.OrderByDescending(s=>s.Count(c=>c=='\\')).ToList()){string rodzic=rodzice[sciezka];if(!String.IsNullOrEmpty(rodzic)&&sumy.ContainsKey(rodzic))sumy[rodzic]+=sumy[sciezka];}
        baza.Wykonaj("UPDATE widok_folderow SET duplikaty=0");foreach(var para in sumy)if(para.Value>0)baza.Wykonaj("UPDATE widok_folderow SET duplikaty=? WHERE sciezka=?",para.Value,para.Key);
    }
    static void OdbudujFoldery(Baza baza,Dictionary<string,StanFolderu> stany,string korzen,double czas,CancellationToken token){
        // Agregacja ogranicza pamięć do folderów; pliki są grupowane przez SQLite.
        foreach(var r in baza.Zapytaj("SELECT p.folder,sum(p.rozmiar),count(*),max(p.zmiana),sum(CASE WHEN typ='filmy' THEN rozmiar ELSE 0 END),sum(CASE WHEN typ='zdjecia' THEN rozmiar ELSE 0 END),sum(CASE WHEN typ='dokumenty' THEN rozmiar ELSE 0 END),sum(CASE WHEN typ='archiwa' THEN rozmiar ELSE 0 END),sum(CASE WHEN typ='inne' THEN rozmiar ELSE 0 END) FROM pliki p WHERE p.sciezka=? COLLATE NOCASE OR (p.sciezka>? COLLATE NOCASE AND p.sciezka<? COLLATE NOCASE) GROUP BY p.folder",korzen,Program.ZakresOd(korzen),Program.ZakresDo(korzen))){string f=(string)r[0];if(!stany.ContainsKey(f)){string rodzic=Path.GetDirectoryName(f);stany[f]=new StanFolderu {Sciezka=f,Rodzic=rodzic,Uwagi="Dane zachowane z pominiętego zakresu — nie odświeżono",Systemowy=CzySystemowy(f)};}var stan=stany[f];stan.Rozmiar=Convert.ToInt64(r[1]);stan.Pliki=Convert.ToInt64(r[2]);stan.Zmiana=Math.Max(stan.Zmiana,Convert.ToDouble(r[3]));for(int i=0;i<5;i++)stan.Typy[i]=Convert.ToInt64(r[i+4]);}
        foreach(var r in baza.Zapytaj("SELECT l.folder,sum(g.rozmiar) FROM lokalizacje_duplikatow l JOIN grupy_duplikatow g ON l.grupa=g.id WHERE l.sciezka=? COLLATE NOCASE OR (l.sciezka>? COLLATE NOCASE AND l.sciezka<? COLLATE NOCASE) GROUP BY l.folder",korzen,Program.ZakresOd(korzen),Program.ZakresDo(korzen)))if(stany.ContainsKey((string)r[0]))stany[(string)r[0]].Duplikaty=Convert.ToInt64(r[1]);
        // Zachowane podfoldery potrzebują całego łańcucha przodków.
        foreach(string sciezka in stany.Keys.ToList()){token.ThrowIfCancellationRequested();string f=sciezka;while(!f.Equals(korzen,StringComparison.OrdinalIgnoreCase)){string rodzic=Path.GetDirectoryName(f.TrimEnd('\\'));if(String.IsNullOrEmpty(rodzic))break;if(rodzic.EndsWith(":"))rodzic+="\\";if(!WZakresie(rodzic,korzen))break;if(stany.ContainsKey(rodzic))break;stany[rodzic]=new StanFolderu {Sciezka=rodzic,Rodzic=Path.GetDirectoryName(rodzic.TrimEnd('\\')),Uwagi="Zakres zachowany z wcześniejszego indeksu"};f=rodzic;}}
        foreach(var stan in stany.Values.OrderByDescending(w=>w.Sciezka.Count(c=>c=='\\')).ToList()){if(stan.Sciezka.Equals(korzen,StringComparison.OrdinalIgnoreCase)||stan.Rodzic==null||!stany.ContainsKey(stan.Rodzic))continue;var rodzic=stany[stan.Rodzic];rodzic.Rozmiar+=stan.Rozmiar;rodzic.Pliki+=stan.Pliki;rodzic.Podfoldery+=stan.Podfoldery+1;rodzic.Zmiana=Math.Max(rodzic.Zmiana,stan.Zmiana);rodzic.Duplikaty+=stan.Duplikaty;for(int i=0;i<5;i++)rodzic.Typy[i]+=stan.Typy[i];}
        var stary=baza.Zapytaj("SELECT rozmiar,pliki,podfoldery,filmy,zdjecia,dokumenty,archiwa,inne,duplikaty FROM widok_folderow WHERE sciezka=?",korzen);long[] poprzednie=new long[9];if(stary.Count>0&&Convert.ToInt64(stary[0][0])>=0)for(int i=0;i<9;i++)poprzednie[i]=Convert.ToInt64(stary[0][i]);
        // Nie zmieniaj daty ostatniego sprawdzenia pominiętych i niedostępnych folderów.
        var stareDaty=new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase);
        if(stany.Values.Any(s=>!String.IsNullOrEmpty(s.Uwagi)))
            foreach(var r in baza.Zapytaj("SELECT sciezka,ostatni_skan FROM widok_folderow WHERE sciezka=? OR (sciezka>? AND sciezka<?)",korzen,Program.ZakresOd(korzen),Program.ZakresDo(korzen)))
                stareDaty[(string)r[0]]=Convert.ToDouble(r[1]);
        baza.Wykonaj("DELETE FROM widok_folderow WHERE (sciezka=? COLLATE NOCASE OR (sciezka>? COLLATE NOCASE AND sciezka<? COLLATE NOCASE)) AND systemowy=0",korzen,Program.ZakresOd(korzen),Program.ZakresDo(korzen));
        foreach(var stan in stany.Values){bool sygnal=SygnalNazwy(Path.GetFileName(stan.Sciezka.TrimEnd('\\')));baza.Wykonaj("INSERT OR REPLACE INTO widok_folderow VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)",stan.Sciezka,stan.Rodzic,Path.GetFileName(stan.Sciezka.TrimEnd('\\')),stan.Rozmiar,stan.Pliki,stan.Podfoldery,stan.Zmiana,stan.Typy[0],stan.Typy[1],stan.Typy[2],stan.Typy[3],stan.Typy[4],stan.Duplikaty,sygnal?1:0,stan.Systemowy?1:0,stan.Uwagi,!String.IsNullOrEmpty(stan.Uwagi)&&stareDaty.ContainsKey(stan.Sciezka)?stareDaty[stan.Sciezka]:czas);}
        var nowy=stany[korzen];long[] aktualne={nowy.Rozmiar,nowy.Pliki,nowy.Podfoldery,nowy.Typy[0],nowy.Typy[1],nowy.Typy[2],nowy.Typy[3],nowy.Typy[4],nowy.Duplikaty};string przodek=nowy.Rodzic;long dodatkowyFolder=stary.Count==0||Convert.ToInt64(stary[0][0])<0?1:0;
        while(!String.IsNullOrEmpty(przodek)){var w=baza.Zapytaj("SELECT rodzic,zmiana,rozmiar FROM widok_folderow WHERE sciezka=?",przodek);if(w.Count==0)break;
double dataPrzodka=Convert.ToDouble(baza.Wartosc("SELECT max(coalesce((SELECT max(zmiana) FROM pliki WHERE folder=?),0),coalesce((SELECT max(zmiana) FROM widok_folderow WHERE rodzic=?),0))",przodek,przodek));
try{var katalogPrzodka=new DirectoryInfo(przodek);if(katalogPrzodka.Exists)dataPrzodka=Math.Max(dataPrzodka,(katalogPrzodka.LastWriteTimeUtc-Program.Epoka).TotalSeconds);}catch(IOException){dataPrzodka=Math.Max(dataPrzodka,Convert.ToDouble(w[0][1]));}
if(Convert.ToInt64(w[0][2])<0){baza.Wykonaj("UPDATE widok_folderow SET uwagi='Odświeżono tylko podfolder — cały zakres nadal nieprzeskanowany' WHERE sciezka=?",przodek);przodek=Convert.ToString(w[0][0]);continue;}
baza.Wykonaj("UPDATE widok_folderow SET rozmiar=rozmiar+?,pliki=pliki+?,podfoldery=podfoldery+?,filmy=filmy+?,zdjecia=zdjecia+?,dokumenty=dokumenty+?,archiwa=archiwa+?,inne=inne+?,duplikaty=duplikaty+?,zmiana=? WHERE sciezka=?",aktualne[0]-poprzednie[0],aktualne[1]-poprzednie[1],aktualne[2]-poprzednie[2]+dodatkowyFolder,aktualne[3]-poprzednie[3],aktualne[4]-poprzednie[4],aktualne[5]-poprzednie[5],aktualne[6]-poprzednie[6],aktualne[7]-poprzednie[7],aktualne[8]-poprzednie[8],dataPrzodka,przodek);przodek=Convert.ToString(w[0][0]);}
    }
}
}
