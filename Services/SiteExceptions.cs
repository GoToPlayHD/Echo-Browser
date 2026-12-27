using System;
using System.Collections.Generic;

namespace EchoBrowser.Services
{
    /// <summary>
    /// Ausnahmen pro Website: Shield aus, Popups erlaubt. Im normalen Profil stehen sie in den Einstellungen. Im
    /// Inkognito-Modus gelten die gespeicherten Ausnahmen weiter, Änderungen bleiben aber nur im Speicher und enden mit
    /// dem letzten Inkognito-Fenster – sonst verriete settings.json, welche Websites man dort besucht hat.
    /// </summary>
    public sealed class SiteExceptions
    {
        private static readonly SiteExceptions NormalProfile = new(incognito: false);
        private static readonly SiteExceptions IncognitoProfile = new(incognito: true);

        public static SiteExceptions ForProfile(bool incognito) => incognito ? IncognitoProfile : NormalProfile;

        private readonly bool _incognito;
        private readonly Dictionary<string, bool> _shieldOff = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, bool> _popupsAllowed = new(StringComparer.OrdinalIgnoreCase);

        private SiteExceptions(bool incognito) => _incognito = incognito;

        public bool IsShieldOff(string? url) => Contains(url, _shieldOff, s => s.WhitelistedShieldDomains);

        public bool ArePopupsAllowed(string? url) => Contains(url, _popupsAllowed, s => s.PopupAllowedDomains);

        public void SetShieldOff(string? url, bool off) => Set(url, off, _shieldOff, s => s.WhitelistedShieldDomains);

        public void SetPopupsAllowed(string? url, bool allowed) => Set(url, allowed, _popupsAllowed, s => s.PopupAllowedDomains);

        /// <summary>Inkognito-Änderungen vergessen (letztes Inkognito-Fenster geschlossen).</summary>
        public void ClearTemporary()
        {
            _shieldOff.Clear();
            _popupsAllowed.Clear();
        }

        private static string? HostOf(string? url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.Length > 0 && !InternalPages.IsInternalUrl(url) ? uri.Host : null;

        private bool Contains(string? url, Dictionary<string, bool> temporary, Func<Models.AppSettings, ICollection<string>> saved)
        {
            if (HostOf(url) is not { } host) return false;
            if (_incognito && temporary.TryGetValue(host, out bool value)) return value;
            return saved(AppSettingsService.Instance.Settings).Contains(host);
        }

        private void Set(string? url, bool value, Dictionary<string, bool> temporary, Func<Models.AppSettings, ICollection<string>> saved)
        {
            if (HostOf(url) is not { } host) return;
            if (_incognito)
            {
                temporary[host] = value;
                return;
            }

            var list = saved(AppSettingsService.Instance.Settings);
            if (value == list.Contains(host)) return;
            if (value) list.Add(host);
            else list.Remove(host);
            AppSettingsService.Instance.Save();
        }
    }
}
