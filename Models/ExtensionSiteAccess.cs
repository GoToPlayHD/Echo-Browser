using System.Collections.Generic;

namespace EchoBrowser.Models
{
    /// <summary>Auf welche Websites eine Erweiterung zugreifen darf – vom Nutzer festgelegt (Services/ExtensionAccess.cs).</summary>
    public sealed class ExtensionSiteAccess
    {
        /// <summary>Wie die Erweiterung es verlangt (Standard), dazu die beim Klick erlaubten <see cref="Sites"/>.</summary>
        public const string Requested = "requested";
        /// <summary>Alle Websites.</summary>
        public const string All = "all";
        /// <summary>Nur die Websites aus <see cref="Sites"/>.</summary>
        public const string OnlySites = "sites";
        /// <summary>Nichts von selbst: Beim Klick auf die Erweiterung fragt Echo nach und merkt sich die <see cref="Sites"/>.</summary>
        public const string OnClick = "click";

        public static readonly IReadOnlyList<string> Modes = new[] { Requested, All, OnlySites, OnClick };

        public string Mode { get; set; } = Requested;

        /// <summary>Hostnamen ohne »www.«; Unterdomains gehören dazu.</summary>
        public List<string> Sites { get; set; } = new();
    }
}
