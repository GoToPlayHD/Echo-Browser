using System.Net;
using System.Text.Json;

namespace EchoBrowser.Services
{
    /// <summary>Seite echo://extensions: alle Erweiterungen und die Einstellungen jeder einzelnen (InternalPages/extensions.html).</summary>
    public static class ExtensionManagerPage
    {
        public const string Url = "echo://extensions";

        public static string UrlFor(string extensionId) => $"{Url}/#{System.Uri.EscapeDataString(extensionId)}";

        /// <param name="state">Stand aus MainWindow.ExtensionManager.cs; Texte darin stammen von Erweiterungen.</param>
        public static string GetHtml(object state, string nonce)
        {
            string html = PageTemplates.Localized("extensions", () => PageLocalizer.Apply(PageTemplates.Raw("extensions.html")));
            html = html.Replace("##THEME_CSS##", ThemeManager.Instance.GetCssVariables());
            html = InternalPageSecurity.InjectToken(html, nonce);
            // Zuletzt: Namen und Beschreibungen bestimmt die Erweiterung. Der Serializer maskiert < > & im <script>
            return html.Replace("##EXTENSIONS_JSON##", JsonSerializer.Serialize(state));
        }
    }
}
