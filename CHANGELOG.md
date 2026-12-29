# Changelog — Clip Forge

## v2.6.0 (2026-12-29) — Bez portu, kolejka eksportu, AMD i Intel, wersja angielska

### Bezpieczeństwo i prywatność
- **Program nie otwiera już portu 8765.** Okno rozmawia z programem bezpośrednio, więc obce strony nie mogą nim sterować.
- Wysłać, skopiować lub pokazać w Eksploratorze można tylko klipy z biblioteki i pliki wyeksportowane przez Clip Forge.
- Aktualizacja sprawdza sumę SHA-256 instalatora i przerywa, gdy się nie zgadza.
- Tytuły ścieżek i nazwy okien nie są już czytane jako HTML.
- Do sklepu Steam trafiają tylko nazwy rozpoznanych gier. Można to wyłączyć w Ustawieniach.
- Nowsza wersja SQLite bez znanej luki. Czcionki nie są już pobierane z internetu.

### Nowe
- **Kodowanie na kartach AMD i Intel** oraz wybór kodera w Ustawieniach.
- **Kolejka eksportu** z postępem i przyciskiem „Anuluj”.
- **Lista gier**: popraw nazwę, dodaj grę albo oznacz „To nie jest gra”.
- **Diagnostyka**: zgubione klatki, użyty koder, ostatnie problemy i plik dziennika.
- **Wersja angielska** interfejsu.
- Biblioteka działa z klawiatury: strzałki, Enter, Shift+F10.

### Naprawione: nagrywanie
- Zwykłe okna nie są już brane za gry, a zmiana okna nie zeruje bufora.
- Discord włączony w trakcie gry trafia na własną ścieżkę bez zerowania bufora.
- Skrót działa także z wciśniętym Shift lub Ctrl. Nieudany zapis daje dźwięk i komunikat.
- Zamknięcie okna chowa program przy zegarze zamiast kończyć nagrywanie. Drugie uruchomienie pokazuje schowane okno.
- Przerwane nagranie jest odzyskiwane przy następnym starcie.
- Usunięte możliwe zawieszenie przy zamykaniu w chwili startu nagrywania.

### Naprawione: edycja i eksport
- Zmiana prędkości daje film o właściwej długości.
- Sklejanie bierze wszystkie ścieżki dźwięku i przyjmuje klipy bez dźwięku.
- Limit rozmiaru jest pilnowany do skutku, także dla GIF-ów.
- Zmniejszony lub przycięty klip zachowuje tytuł, opis, folder, gwiazdkę i markery.
- Znak „%” w napisie na filmie nie psuje eksportu.
- Przyciski eksportu są widoczne także w węższym oknie.
- Awaria w trakcie zapisu nie zeruje ustawień.

### Dla programistów
- Testy (`tests/ClipForge.Tests`), GitHub Actions i skrypt `tools/installer.proj`.
- `app.js` i serwer podzielone na mniejsze pliki. Błędy trafiają do dziennika zamiast znikać.
- Dodana informacja o licencjach składników, m.in. FFmpeg na GPL v3.

---

## v2.5.1 (2026-12-19) — Zero-Copy GPU Capture (`ddagrab` → NVENC) & Niższe zużycie GPU/CPU/RAM

- **Zero-Copy GPU pipeline (`ddagrab` → `av1_nvenc` / `hevc_nvenc` / `h264_nvenc`)**: Przy nagrywaniu z NVENC w natywnej rozdzielczości (bez downscalingu i HDR tonemap) klatki D3D11 trafiają bezpośrednio z VRAM do enkodera NVENC z pominięciem `hwdownload` przez PCIe. W testach na monitorze 1440p60 zmniejsza to obciążenie silnika 3D GPU z **~3% do ~0,9%**, zużycie RAM `ffmpeg.exe` z **~249 MB do ~112 MB**, a zużycie CPU z **~6,9% do ~0,3%**.
- **Automatyczny 2-stopniowy fallback**: Jeśli konfiguracja sterownika nie obsłuży zero-copy, Clip Forge automatycznie przełączy się na `ddagrab + hwdownload`, a w razie potrzeby na `gdigrab`.
- **Lżejszy preset NVENC dla bufora Replay (`-preset p1` w tle, `-preset p2` przy nagrywaniu ręcznym)**: Mniejsze obciążenie enkodera wideo w trakcie ciągłego działania Instant Replay bez zauważalnej straty jakości.
- **Usunięcie nadmiarowego drugiego przejścia filtra `scale`**: Parzyste wymiary przechwytywania okna wyliczane są bezpośrednio w C#, a przy downscalingu (np. 1440p → 1080p) obraz przechodzi teraz tylko przez jeden filtr skalujący.

---

## v2.5.0 (2026-12-08) — Głosowe klipowanie (100% offline PL/EN) & Automatyczny import klipów Medal.tv

### Głosowe klipowanie (Hands-Free Offline Voice Trigger)
- **Zapisywanie klipu głosem na dowolną frazę**: Wypowiedz hasło (domyślnie `klipuj`, `zapisz klip`, `zapisz to`, `nagraj to`, `clip that` lub własne frazy wpisane po przecinku), a Clip Forge natychmiast zapisze klip z aktywnego bufora Replay — bez odrywania rąk od myszy i klawiatury!
- **100% offline silnik `Vosk` (Polski 50 MB / English 39 MB)**: Nie wymaga instalowania pakietów mowy Windows, kont ani chmury — lekki model pobiera się jednorazowo na żądanie dopiero po włączeniu funkcji.
- **Inteligentny Energy Gate (0% CPU w ciszy) & brak blokady mikrofonu**: Natywne współdzielone przechwytywanie `winmm` działa równolegle z Discordem, grą i nagrywaniem mikrofonu Clip Forge. Nasłuchuje tylko przy aktywnym buforze Replay (lub w trybie testu), z konfigurowalną **czułością dopasowania** (`Ścisła` / `Normalna` / `Luźna`), **Cooldownem** (`4–30 s`) i żywym **Testem mikrofonu** pokazującym na bieżąco co program usłyszał.

### Pełna obsługa i automatyczne wykrywanie klipów Medal.tv
- **Automatyczne wykrywanie folderów Medal.tv (tak jak SteelSeries Moments)**: Clip Forge automatycznie odczytuje ścieżkę klipów z konfiguracji Medal (`%APPDATA%\Medal\store\settings.json`) oraz skanuje standardowe lokalizacje (`C:\Medal\Clips`, `D:\Medal\Clips`, `Videos\Medal`) i dopisuje je do obserwowanych folderów (z poszanowaniem ręcznie usuniętych ścieżek + przycisk **„Wykryj Medal / SteelSeries”** w Ustawieniach).
- **Rozpoznawanie źródła `Medal`, gier i okładek Steam**: Nowy filtr **`Medal`** na pasku galerii obok `SteelSeries`, inteligentne parsowanie nazw plików `MedalTV<NazwaGry><Data>.mp4` i podfolderów z automatycznym dopasowaniem do okładek gier Steam oraz czytelnymi tytułami.

---

## v2.4.0 (2026-12-08) — Creator & Pro Capture Update (Link Sharing, 9:16 Blur, Cenzura, Soundboard, Profile per-gra & Sesje)

### 1-Klik udostępnianie bez konta i Discord Webhook
- **Udostępnianie linkiem (`Catbox.moe` do 200 MB bez rejestracji)**: Jedno kliknięcie w menu PPM na klipie lub po eksporcie w edytorze wysyła plik do 200 MB i automatycznie kopiuje bezpośredni, odtwarzalny link do schowka (`Ctrl+V` na Discordzie bez limitu 10 MB!). Opcjonalne wsparcie własnego `Catbox Userhash` w Ustawieniach.
- **Bezpośrednia wysyłka na `Discord Webhook`**: Skonfiguruj URL webhooka w Ustawieniach i wysyłaj klipy 1 kliknięciem na wybrany kanał Discorda — pliki ≤ 10 MB lecą jako natywny załącznik, a większe (do 200 MB) automatycznie przesyłają się na Catbox i wklejają link z podglądem.

### Kreatywny pakiet NLE („Discord & Shorts”)
- **Pionowy format `9:16 Blur` (`1080×1920` / `720×1280`)**: Zamiast ucinać minimapę i killfeed, umieszcza pełny kadr `16:9` na środku pionowego płótna z gładko rozmytym tłem wideo (gotowe pod TikTok / YouTube Shorts / Reels).
- **Interaktywna cenzura stref (`Blur` / `Mozaika`)**: Dodaj jedną lub wiele przeciągalnych i skalowalnych ramek bezpośrednio na podglądzie wideo, aby jednym kliknięciem zamazać czat w grze, nicki lub prywatne powiadomienia.
- **Napis na wideo (`Punchline Text Overlay`)**: Szybkie dodawanie czytelnego tekstu z czarnym obrysem (`Segoe UI Bold`) na górze, środku lub dole kadru z podglądem WYSIWYG na żywo w edytorze.
- **Eksport Audio & `Discord Soundboard` (MP3 / OGG / WAV)**: Wyodrębniaj samo audio z wybranych ścieżek (z uwzględnieniem `Solo/Mute`, suwaków głośności, `Duckingu` i `Denoise`) — w tym 1-klik preset **Discord Soundboard** (automatycznie ≤ 5.0 s, normalizacja `loudnorm`, ≤ 512 KB, kopiowanie do schowka).

### Pro Capture, Profile per-gra i Oś Sesji
- **Sprzętowe przechwytywanie okien GPU DXGI (`ddagrab` z wycinkiem okna)**: Koniec z czarnym ekranem w grach DirectX 12 / Vulkan w trybie przechwytywania okna (`gdigrab` pozostaje bezpiecznym fallbackiem).
- **Filtr mikrofonu na żywo podczas nagrywania**: Opcjonalny filtr dolnoprzepustowy (`85 Hz`) i odszumianie FFT (`afftdn`) aplikowane bezpośrednio na ścieżkę mikrofonu w trakcie nagrywania.
- **Automatyczne profile per-gra (`Auto-Profile`)**: Ustaw w Ustawieniach osobne parametry dla konkretnych gier (rozdzielczość, FPS, jakość, długość bufora oraz opcję **„Nie nagrywaj muzyki”** pomijającą Spotify/przeglądarkę) — Clip Forge sam przełącza profil po uruchomieniu gry.
- **Tryb Sesji (bufor do 60–120 min) & widok `Sesje` w galerii**: Rozszerzono suwak bufora dyskowego do 2 godzin (`7200 s`) i dodano przełącznik `Siatka | Sesje`, który grupuje klipy z jednego posiedzenia (odstęp ≤ 90 min) z przyciskiem **„Sklej sesję w kompilację”**.

---

## v2.3.2 (2026-12-08) — Drastyczna redukcja zużycia RAM (ffmpeg + ClipForge w tle) i Windows Job Object

- **Prawie 2× mniej RAM w `bin\ffmpeg.exe` (~480 MB WS / 904 MB Priv → ~225 MB WS)**: Ograniczono liczbę wątków filtrów wideo (`-threads 2 -filter_threads 1 -filter_complex_threads 1`), zmniejszono kolejki wejściowe (`-thread_queue_size 16` wideo / `64` audio) oraz zoptymalizowano NVENC (`-tune ll -bf 0 -surfaces 4 -rc-lookahead 0`) bez utraty jakości obrazu.
- **Brak puchnięcia RAM w `ClipForge.exe` przy wielogodzinnym działaniu w tle (~765 MB → ~115 MB + sam bufor)**: Przepisano bufor RAM na pulowane bloki `64 KB` (`ArrayPool<byte>.Shared`), które omijają .NET Large Object Heap (LOH) i są natychmiast zwracane po wygaśnięciu klastra — zero fragmentacji nawet po 24h działania!
- **Automatyczne usypianie WebView2 w zasobniku (`TrySuspendAsync`)**: Po zamknięciu okna do System Tray silnik UI usypia się i zwalnia ~150–250 MB RAM, a po kliknięciu ikony w zasobniku wybudza się błyskawicznie.
- **Windows Job Object (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`)**: Proces `bin\ffmpeg.exe` jest na poziomie systemu Windows na stałe powiązany z `ClipForge.exe` — nigdy nie zostanie osierocony w tle nawet przy nagłym zamknięciu aplikacji.

---

## v2.3.1 (2026-12-06) — Optymalizacja miejsca na dysku (3× mniejsze klipy + Auto-czyszczenie Cache)

### Mniejsze klipy bez utraty jakości
- **Domyślny kodek `Auto (AV1 / HEVC NVENC)` + zoptymalizowane presety jakości**: Na kartach RTX 40/50 klipy nagrywają się w sprzętowym AV1 NVENC (na RTX 20/30 w HEVC), zmniejszając wagę 1-minutowego klipu 1080p60 z **~130 MB do ~40–50 MB (~3× mniej miejsca)** przy zachowaniu ostrości obrazu.
- **Audio Opus VBR (`96 kbps`) zamiast 6× `192 kbps` AAC**: W chwilach ciszy (np. wyciszony mikrofon lub zapauzowane Spotify) Opus VBR schodzi niemal do `0 kbps`, oszczędzając 70–85% miejsca na ścieżkach audio.
- **Automatyczne pomijanie pustych (cichych) ścieżek przy zapisie klipu**: Jeśli któraś aplikacja nie wydała żadnego dźwięku (`< -65 dB`), zostaje automatycznie usunięta przy zapisie klipu (`-c copy`), utrzymując plik lekki i czysty.
- **1-klik „Zmniejsz rozmiar (AV1, zachowaj ścieżki)”**: Dostępne w menu PPM na klipie oraz na pasku zbiorczego zaznaczania — przekodowuje ciężkie stare klipy (np. 130 MB → 35 MB) do AV1/HEVC + Opus **z zachowaniem wszystkich osobnych ścieżek audio** i przeniesieniem starego pliku do Kosza Windows.

### Eliminacja ukrytego puchnięcia cache
- **Auto-czyszczenie osieroconego `replay_buffer` przy starcie**: Naprawiono błąd, przez który stare segmenty z poprzednich sesji potrafiły zalegać w `data\cache\replay_buffer` i zajmować gigabajty.
- **Automatyczny limit LRU dla `cache/tracks` (maks. 100 MB) i `cache/frames` (maks. 25 MB)**: Tymczasowe wypakowane ścieżki audio z edytora są automatycznie przycinane w tle (z obsługą natywnego `.webm` dla Opus).
- **Panel „Pamięć i pliki tymczasowe (Cache)” w Ustawieniach**: Pokazuje dokładnie ile zajmują Nagrania, Eksporty, Cache ścieżek i Bufor + przycisk **„Wyczyść cache”** (nigdy nie usuwa Twoich klipów ani eksportów).

---

## v2.3.0 (2026-12-04) — Recording Stability, Grouped Mixer, Ducking & Interactive Storage Cleanup

### Naprawy krytyczne i stabilność nagrywania
- **Naprawiono błąd startu nagrywania (`Parsed_scale_d3d11_0: Unsupported pixel format`)**: Zastąpiono problematyczny `scale_d3d11` stabilnym potokiem `ddagrab (output_fmt=8bit) → hwdownload → scale → NVENC` oraz dodano automatyczny fallback na `gdigrab` w razie błędu DXGI.
- **Odfiltrowanie szumu aplikacji audio**: `Clip Forge`, `msedgewebview2`, `explorer`, `steamwebhelper`, `steam`, `wallpaper64` i procesy systemowe nie zajmują już cennych slotów ścieżek audio.
- **Bezalokacyjny bufor RAM (0 presji na GC)** + **3 tryby bufora (`Auto` / `Zawsze RAM` / `Zawsze Dysk`)** + **żywy kalkulator rozmiaru MB** przy suwaku + **wybór własnego folderu/dysku** dla bufora dyskowego.
- **Bezpieczne dynamiczne audio**: Nie zeruje już bufora w środku meczu przy losowych dźwiękach z przeglądarki — odświeża ścieżki przy uruchomieniu/zmianie gry.
- **5-sekundowa tolerancja dla auto-pauzy DRM/Netflix** (szybki klik na drugim monitorze nie kasuje bufora gry) + pola **własnych słów kluczowych i wyjątków** w Ustawieniach.
- **Auto-Recovery po Alt-Tab / zmianie rozdzielczości (4:3 stretched)**: Automatyczne wznawianie bufora Replay po resecie DXGI (do 3 prób na minutę).

### Nowe funkcje w edytorze NLE i bibliotece
- **Przyciszanie fragmentu audio (Ducking `0%–75%`)**: Oprócz pełnego wyciszenia (`0%`) można teraz płynnie przyciszyć wybrany fragment dowolnej ścieżki (np. `15%`, `25%`, `40%`, `60%`) — działa zarówno w **podglądzie na żywo**, jak i w eksporcie FFmpeg (z pomarańczową nakładką `%` na fali dźwiękowej).
- **Uproszczony mikser z grupowaniem (`Game` / `Chat` / `Mic` / `Media`) z rozwijaniem aplikacji**: Możesz sterować całą grupą jednym suwakiem albo kliknąć `▸ N apek`, żeby rozwinąć konkretne aplikacje (`Discord`, `Spotify`, `Gra`, przeglądarka) i regulować każdą z osobna. Przełącznik dostępny zarówno w Ustawieniach, jak i bezpośrednio na pasku edytora.
- **Powiększanie/pomniejszanie edytora myszką + kontrola ścieżek**: Przeciągalny pasek podziału (`ns-resize`, dwuklik = reset) między podglądem wideo a osią czasu, przycisk zmiany wysokości ścieżek (`Kompakt / Standard / Duże`), zwijanie pojedynczych ścieżek (`▾`/`▸`) oraz ich ukrywanie/usuwanie (`✕`) z możliwością przywrócenia.
- **Interaktywna propozycja czyszczenia limitu dysku**: Po przekroczeniu limitu GB Clip Forge nie usuwa już klipów w ciemno — pokazuje baner i okno z miniaturkami najstarszych nieulubionych klipów, podglądem zwolnionego miejsca, checkboxami i przyciskiem `⭐ Zachowaj (Ulubione)`.
- **Uchwyty przycinania na podzielonych segmentach po `Split (S)`** + obsługa **multi-segment w `Lossless Trim` (`-c copy`)** + jasne etykiety kodeków pod Discorda (`H.264 100% inline` / `AV1 2× ostrzejszy` / `HEVC archiwum`).

---

## v2.2.0 (2026-12-04) — Power-User Studio Update

### Rejestrator, Bufor RAM i Prywatność
- **Bufor Replay w pamięci RAM (zero zapisów na SSD)**: Klastry Matroska trzymane są bezpośrednio w pamięci RAM — zero zużycia TBW dysku podczas grania oraz natychmiastowy zapis z domknięciem ostatnich ułamków sekundy (koniec z ucinaniem ostatnich 0–2s akcji). W trybie dyskowym również dodano bezpieczną kopię aktywnego segmentu.
- **Auto-pauza na DRM / Netflix / aplikacje prywatne (przełącznik w Ustawieniach)**: Opcjonalna ochrona prywatności wykrywająca Netflix, Disney+, Prime Video, Max, Apple TV, okna Incognito/InPrivate, menedżery haseł (1Password/Bitwarden/KeePass) oraz bankowość — wstrzymuje nagrywanie i automatycznie je wznawia po przełączeniu okna.
- **Auto-detekcja aktywnej gry i tryb „Nagrywaj tylko w grze”**: Automatyczne rozpoznawanie uruchomionej gry (`GetForegroundWindow` + katalog Steam/Epic/Riot), przypisywanie zapisanych klipów prosto do właściwej gry oraz opcjonalny auto-start/auto-stop bufora przy starcie i zamknięciu gry.
- **Dynamiczne dodawanie nowych aplikacji audio**: Jeśli uruchomisz grę lub Discorda *po* starcie bufora Replay, Clip Forge automatycznie odświeży sesję WASAPI, aby nowo otwarte aplikacje dostały własne suwaki głośności w edytorze.
- **Sprzętowe kodeki HEVC (H.265) i AV1 NVENC + 120 FPS + Tonemapping HDR → SDR**: Wsparcie dla `hevc_nvenc` i `av1_nvenc` na kartach RTX 40/50, skalowanie `scale_d3d11` po stronie GPU (mniejsze obciążenie CPU/PCIe) oraz opcjonalny tonemapping HDR → SDR dla monitorów HDR.
- **Trzy globalne skróty + Zakładki/Markery + Dyskretny OSD**:
  - Główny skrót klipu (`Alt+F10`), drugi skrót o osobnej długości (np. `Alt+F9` = 30s) oraz skrót markera (`Alt+F8`) wbijający żółte znaczniki na osi czasu.
  - Opcjonalny mikroskopijny wskaźnik stanu nagrywania OSD w prawym górnym rogu ekranu + sygnał dźwiękowy w razie nieoczekiwanego błędu enkodera.
- **Automatyczny limit miejsca na dysku (Storage Quota)**: Opcja `Maks. 20 / 50 / 100 / 200 GB`, automatycznie przenosząca najstarsze *nieulubione* nagrania do Kosza Windows po przekroczeniu limitu.

### Edytor NLE
- **Przybliżanie osi czasu (Timeline Zoom `1×–10×`)**: Płynny zoom przez `Ctrl + scroll` lub przyciski `− / +`.
- **Dzielenie i wycinanie fragmentów ze środka (`Split — S`)**: Podziel klip na segmenty, usuń nudne fragmenty ze środka (`✕` lub `Delete`), a eksport płynnie sklei pozostałe części.
- **Cofnij / Ponów (`Ctrl+Z` / `Ctrl+Y`)**, **skok co 1 klatkę (`,` / `.` / `←` / `→`)** oraz **sterowanie `J / K / L`**.
- **Bezstratne przycinanie (`Lossless Trim` — `-c copy`, 0.2s)** z opcjonalnym przeniesieniem oryginału do Kosza Windows.
- **Zrzut klatki PNG prosto do schowka (`Ctrl+V`)** z uwzględnieniem aktywnego kadrowania (`9:16` / `1:1` / `4:5`).
- **Podgląd na żywo dla `Denoise` + suwak Master Volume**: Web Audio API filtr górnoprzepustowy + kompresor głosu w podglądzie na żywo.
- **Kontrola prędkości (`0.5×–2×`), płynny Fade-in/out audio (`0.25s`), kodek HEVC/AV1 przy eksporcie oraz opcja zachowania osobnych ścieżek audio (dla DaVinci Resolve / Premiere)**.

### Biblioteka i Organizacja
- **Podgląd wideo po najechaniu myszką (Hover Scrubbing)**: Przesuwanie kursorem po miniaturce klipu w galerii płynnie przewija podgląd klatek bez otwierania edytora.
- **Zaznaczanie wielu klipów naraz (`Ctrl+Click` / `Shift+Click`)**: Pasek zbiorczych akcji — usuwanie wielu klipów do Kosza, przenoszenie do folderu oraz **sklejanie zaznaczonych klipów w jedną kompilację MP4**.
- **Zniesienie limitu 600 klipów**: Obsługa wieloletnich bibliotek do 10 000 klipów.

---

## v2.1.2 (2026-12-03)
- Automatyczne dopasowywanie Steam AppID dla niezainstalowanych gier i pobieranie okładek z lokalnego `librarycache` (z cache `steam_appid_map.json`).
- Naprawa dzielenia nazw CamelCase (`tModLoader`, `PowerWash Simulator`, `GeoGuessr Steam Edition`).

## v2.1.1 (2026-12-03)
- Naprawa argumentów instalatora podczas aktualizacji (`--update`) oraz bezpieczne zamykanie zablokowanego `ffmpeg.exe`.
- Lokalny skaner priorytetowy okładek Steam (`appcache\librarycache` z obsługą podfolderów SHA-1).

## v2.1.0 (2026-12-03)
- 8 profesjonalnych motywów studyjnych + niezależny wybór akcentu + tryby powierzchni/gęstości/skali UI.
- Odszumianie głosu `Denoise`, własny rejestrator skrótów klawiszowych i przycisków myszy, menu kontekstowe PPM.

## v2.0.0 (2026-12-03)
- Natywna aplikacja Windows 11 (.NET 10 WPF + WebView2 + WASAPI Process Loopback + FFmpeg NVENC) oraz instalator `ClipForge-Setup.exe` z auto-aktualizacją z GitHub Releases.
