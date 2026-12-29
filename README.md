<div align="center">

<img src="docs/images/hero-banner.svg" alt="Clip Forge Banner" width="100%" />

<br />

[![Release](https://img.shields.io/github/v/release/Pietereq/clip-forge?style=for-the-badge&color=14b8a6&label=Wersja)](https://github.com/Pietereq/clip-forge/releases/latest)
[![Platform](https://img.shields.io/badge/Windows%2011-x64-0078D6?style=for-the-badge&logo=windows11&logoColor=white)](https://github.com/Pietereq/clip-forge/releases/latest)
[![Stack](https://img.shields.io/badge/.NET%2010-WPF%20%2B%20WebView2-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)](#architektura)
[![GPU](https://img.shields.io/badge/GPU-NVIDIA%20%2B%20AMD%20%2B%20Intel-76B900?style=for-the-badge)](#najważniejsze-funkcje)
[![License](https://img.shields.io/github/license/Pietereq/clip-forge?style=for-the-badge&color=334155)](LICENSE)

<br />

### **[⬇ Pobierz instalator ClipForge-Setup.exe (Windows 11 x64)](https://github.com/Pietereq/clip-forge/releases/latest)**

*Lekka, natywna aplikacja desktopowa na Windows 11 do zarządzania klipami z gier, wielościeżkowego nagrywania Instant Replay oraz kompresji jednym kliknięciem pod limit Discorda (10 MB) z automatycznym kopiowaniem do schowka (`Ctrl+V`).*

</div>

---

<div align="center">
  <img src="docs/images/editor-preview.svg" alt="Clip Forge Preview" width="100%" />
</div>

---

## Najważniejsze funkcje

| Moduł | Możliwości |
| :--- | :--- |
| **Instant Replay & Nagrywanie GPU** | Przechwytywanie wybranego okna z podglądem na żywo (`PrintWindow`) lub monitora (`ddagrab`). Koduje **NVIDIA NVENC, AMD AMF, Intel QSV** albo procesor. Bufor Replay **30 s – 120 min**, 5 presetów jakości, `30 / 60 / 120 fps`, rozdzielczości do **4K**. |
| **Auto-Audio Per Aplikacja (WASAPI)** | Windows 11 **WASAPI Process Loopback** — domyślnie automatycznie przechwytuje wszystkie aktywne aplikacje (Gra, Discord, Spotify, przeglądarka) oraz mikrofon jako **osobne ścieżki audio** w jednym pliku. Program włączony w trakcie gry, np. Discord, dołącza bez zerowania bufora. |
| **Edytor NLE z waveformami** | Prawdziwe kolorowe fale dźwiękowe (260 słupków/tor), suwaki głośności **0% – 200%** z odsłuchem na żywo (Web Audio `GainNode`), wyciszanie fragmentów na osi czasu (`M`), kadrowanie **9:16 / 1:1 / 4:5** oraz przycisk **`Denoise`** (studyjny łańcuch FFmpeg `highpass` + `afftdn` + `acompressor` + `dynaudnorm`). |
| **Kompresor pod Discorda (10 MB)** | Dobiera bitrate i rozdzielczość pod limit **10 MB** (lub 50 MB / własny MB / Max), koduje kartą graficzną **w kilka sekund**, pilnuje limitu (także dla GIF-ów) i **od razu kopiuje plik do schowka (`Ctrl+V`)**. Obsługuje `MP4`, `WebM`, `MKV` i `GIF`. Eksporty czekają w **kolejce**, a każdy można anulować. |
| **Biblioteka & Okładki Gier** | Obserwuje foldery na żywo (np. **SteelSeries Moments**, ShadowPlay, OBS, nagrania Clip Forge), pobiera lokalne okładki ze **Steam** (+ detekcja **Epic** i **Riot**), obsługuje własne foldery, ulubione (`★`), opisy oraz menu kontekstowe pod prawym przyciskiem myszy (szybki eksport 10 MB, zmiana nazwy, Kosz Windows). |
| **Natywna wygoda Windows 11** | Własny globalny skrót klawiszowy lub przycisk myszy (**`Mouse4` / `Mouse5` / dowolna kombinacja**), autostart w zasobniku (**System Tray**), własne animowane powiadomienie nakładkowe WPF (nie zabiera focusu z gry), dźwięk potwierdzenia (chime), **8 skalibrowanych motywów Pro** (`DaVinci Studio`, `Linear Dark`, `Pitch OLED`, `Studio Graphite`, `Nord Frost`, `Mocha Craft`, `Pro Crimson`, jasny `Daylight Studio`) + niezależny wybór akcentu, stylu powierzchni (`Flat` / `Głębia` / `Kontrast`), gęstości i skali UI, synchronizacja z Windhawk `liveArtColor` oraz **aktualizacje z GitHub Releases** ze sprawdzaniem sumy SHA-256. |
| **Kontrola** | Lista gier z opcją **„To nie jest gra”**, ekran **Diagnostyka** (zgubione klatki, użyty koder, ostatnie problemy), interfejs po **polsku i angielsku**, obsługa klawiaturą. |

---

## Instalacja i automatyczne aktualizacje

1. Pobierz najnowszy instalator **`ClipForge-Setup.exe`** ze strony [GitHub Releases](https://github.com/Pietereq/clip-forge/releases/latest).
2. Uruchom instalator — zainstaluje aplikację w `%LOCALAPPDATA%\ClipForge` (bez uprawnień administratora), doda skróty z ikoną na Pulpit i do Menu Start oraz wpis w *Dodaj lub usuń programy*.
3. **Automatyczne aktualizacje**: Clip Forge automatycznie sprawdza `GitHub Releases` po uruchomieniu. Gdy pojawi się nowsza wersja, wyświetla powiadomienie w pasku bocznym i w Ustawieniach — jedno kliknięcie pobiera i instaluje aktualizację z zachowaniem Twojej bazy klipów i ustawień.

> **Wymagania:** Windows 11 x64, [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0), Microsoft Edge WebView2 Runtime (wbudowany w Windows 11). `FFmpeg` jest dołączony do instalatora.

---

## Skróty klawiszowe

| Skrót | Działanie |
| :--- | :--- |
| **`Alt + F10`** *(lub własny / `Mouse4` / `Mouse5`)* | Zapisz klip z bufora Instant Replay (działa globalnie w grach) |
| **`Spacja`** | Odtwórz / Pauza w edytorze |
| **`I` / `O`** | Ustaw początek / koniec przycinania w miejscu playheada |
| **`M`** | Dodaj wyciszenie fragmentu audio na osi czasu |
| **`←` / `→`** | Przesuń podgląd o ±0.5 s |
| **`Ctrl + Enter`** | Eksportuj pod Discorda i skopiuj do schowka (`Ctrl+V`) |
| **Strzałki / `Enter` / `Shift + F10`** | Biblioteka: wybór klipu, otwarcie, menu klipu |
| **`F11`** | Tryb pełnoekranowy aplikacji |
| **`Esc`** | Wróć z edytora do biblioteki |

---

## Architektura

```mermaid
flowchart LR
    UI["Okno WPF + WebView2<br/>(web/index.html, web/js)"] <-->|"żądania i zdarzenia wewnątrz okna, bez portu"| SRV["AppBridge"]
    SRV --> REC["ClipRecorder + ReplayRing<br/>(ddagrab, NVENC / AMF / QSV)"]
    SRV --> WASAPI["WasapiEngine<br/>(Process Loopback)"]
    SRV --> JOBS["JobQueue"] --> COMP["CompressorEngine<br/>(FFmpeg)"]
    SRV --> SCAN["ClipScanner, GameCatalog, GameDetector<br/>(SQLite)"]
    SRV --> UPD["UpdateService<br/>(GitHub Releases + SHA-256)"]
```

---

Program nie otwiera żadnego portu. Strona w oknie rozmawia z programem przez WebView2, więc inne strony i programy nie mają do niej dostępu. Do internetu wychodzą tylko: sprawdzanie aktualizacji, okładki gier ze Steama (można wyłączyć) oraz to, co sam udostępnisz.

---

## Budowanie ze źródeł

```powershell
# Uruchomienie z kodu
dotnet run --project src/ClipForge

# Testy (eksporty potrzebują ffmpeg w PATH albo w zmiennej CLIPFORGE_FFMPEG)
dotnet test tests/ClipForge.Tests

# Instalator: dist\ClipForge-Setup.exe
dotnet build tools/installer.proj -p:Ffmpeg=C:\sciezka\ffmpeg.exe
```

---

<div align="center">
  <sub>Stworzone dla graczy na Windows 11 • Licencja <a href="LICENSE">MIT</a> • <a href="THIRD-PARTY-NOTICES.md">Składniki innych autorów</a> (m.in. FFmpeg na GPL v3)</sub>
</div>
