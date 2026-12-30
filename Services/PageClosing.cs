using System;
using System.Reflection;
using Microsoft.Web.WebView2.Wpf;

namespace EchoBrowser.Services
{
    /// <summary>
    /// Schließt sich eine Seite selbst (window.close(), etwa das Fenster einer Anmeldung), schließt das WPF-Steuerelement von
    /// WebView2 das ganze Fenster, in dem es steckt – hier also Echo mit allen Tabs. Eine Einstellung dafür gibt es nicht.
    /// Deshalb wird sein Handler abgemeldet; was sich schließt, entscheidet der Handler von Echo.
    /// </summary>
    public static class PageClosing
    {
        /// <summary>Nach dem Bereitstellen der WebView aufrufen.</summary>
        public static void KeepWindowOpen(WebView2 webView)
        {
            if (FindHandler(webView) is { } handler) webView.CoreWebView2.WindowCloseRequested -= handler;
            else Log.Error("WebView2 schließt bei window.close() das ganze Fenster: Handler nicht gefunden");
        }

        /// <summary>
        /// Privat im SDK: Das Steuerelement reicht alles an ein inneres Objekt weiter, und das hat den Handler. Ob es ihn nach
        /// einem Update noch gibt, prüft ein Test.
        /// </summary>
        internal static EventHandler<object>? FindHandler(WebView2 webView)
        {
            const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            foreach (var field in typeof(WebView2).GetFields(Private))
            {
                var method = field.FieldType.GetMethod("CoreWebView2_WindowCloseRequested", Private);
                if (method != null && field.GetValue(webView) is { } inner)
                {
                    return (EventHandler<object>?)Delegate.CreateDelegate(typeof(EventHandler<object>), inner, method, throwOnBindFailure: false);
                }
            }
            return null;
        }
    }
}
