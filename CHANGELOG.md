# Changelog — Clip Forge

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
