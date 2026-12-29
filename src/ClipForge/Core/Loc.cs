namespace ClipForge.Core;

/// <summary>Texts shown outside the page: tray menu, notifications, message boxes. The page has its own dictionary (web/js/i18n.js).</summary>
public static class Loc
{
    public static bool English { get; set; }
    public static string T(string polish, string english) => English ? english : polish;
}
