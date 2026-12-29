# Składniki innych autorów / Third-party components

Kod Clip Forge jest na licencji [MIT](LICENSE). Instalator zawiera też programy i biblioteki innych autorów, każdy na własnej licencji.

*Clip Forge itself is MIT-licensed. The installer also contains the components below, each under its own license.*

| Składnik | Licencja | Źródło |
| :--- | :--- | :--- |
| **FFmpeg** 9.0.2 (essentials build, gyan.dev) | [GPL v3](licenses/GPL-3.0.txt) | kod: <https://ffmpeg.org/download.html#get-sources>, użyte wydanie i opis budowania: <https://www.gyan.dev/ffmpeg/builds/> |
| x264, x265 (wewnątrz FFmpeg) | GPL v2 lub nowsza | <https://www.videolan.org/developers/x264.html>, <https://www.x265.org/> |
| Vosk | Apache 2.0 | <https://github.com/alphacep/vosk-api> |
| Microsoft.Data.Sqlite | MIT | <https://github.com/dotnet/efcore> |
| SQLitePCLRaw | Apache 2.0 | <https://github.com/ericsink/SQLitePCL.raw> |
| SQLite | domena publiczna | <https://sqlite.org/copyright.html> |
| Microsoft Edge WebView2 SDK | licencja Microsoft (BSD) | <https://www.nuget.org/packages/Microsoft.Web.WebView2> |

FFmpeg jest osobnym programem (`bin/ffmpeg.exe`). Clip Forge uruchamia go jak każdy inny program i nie jest z nim połączony w jeden plik. Możesz go podmienić na własną wersję.

*FFmpeg is a separate program (`bin/ffmpeg.exe`) that Clip Forge starts as a process. You may replace it with your own build.*
