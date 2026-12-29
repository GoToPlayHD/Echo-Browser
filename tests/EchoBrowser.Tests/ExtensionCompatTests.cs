using System.IO;
using System.Text.Json;
using EchoBrowser.Services;
using Xunit;

namespace EchoBrowser.Tests;

/// <summary>Kompatibilitätsschicht vor dem Service Worker einer Erweiterung (chrome.tabs.create liefert in WebView2 kein Tab).</summary>
public class ExtensionCompatTests
{
    private static string NewExtension(string manifest)
    {
        string dir = Path.Combine(Path.GetTempPath(), "echo-compat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "manifest.json"), manifest);
        // Ordner des Service Workers anlegen wie in einer echten Erweiterung
        if (System.Text.RegularExpressions.Regex.Match(manifest, "\"service_worker\": \"/?([a-z]+)/") is { Success: true } sub)
        {
            Directory.CreateDirectory(Path.Combine(dir, sub.Groups[1].Value));
        }
        return dir;
    }

    private static string Worker(string dir) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "manifest.json")))
            .RootElement.GetProperty("background").GetProperty("service_worker").GetString()!;

    [Fact]
    public void ClassicServiceWorker_LoadsCompatFirst()
    {
        string dir = NewExtension("""{ "manifest_version": 3, "name": "WEB.DE MailCheck", "background": { "service_worker": "js/background-mailcheck.js" } }""");
        try
        {
            Assert.True(ExtensionCompat.Apply(dir));

            // Im Ordner des Originals – sonst lösen importScripts() und fetch() relative Pfade falsch auf
            Assert.Equal("js/" + ExtensionCompat.WrapperFileName, Worker(dir));
            string wrapper = File.ReadAllText(Path.Combine(dir, "js", ExtensionCompat.WrapperFileName));
            Assert.Contains("importScripts(\"/echo-compat.js\", \"./background-mailcheck.js\")", wrapper);
            Assert.Contains("chrome.tabs", File.ReadAllText(Path.Combine(dir, ExtensionCompat.CompatFileName)));
            // Name mit Sonderzeichen bleibt lesbar
            Assert.Contains("\"WEB.DE MailCheck\"", File.ReadAllText(Path.Combine(dir, "manifest.json")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ModuleServiceWorker_UsesImports()
    {
        string dir = NewExtension("""{ "manifest_version": 3, "background": { "service_worker": "/background/background.js", "type": "module" } }""");
        try
        {
            Assert.True(ExtensionCompat.Apply(dir));
            string wrapper = File.ReadAllText(Path.Combine(dir, "background", ExtensionCompat.WrapperFileName));
            Assert.Contains("import \"/echo-compat.js\";", wrapper);
            Assert.Contains("import \"./background.js\";", wrapper);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ApplyingTwice_KeepsTheOriginalWorker()
    {
        string dir = NewExtension("""{ "manifest_version": 3, "background": { "service_worker": "bg.js" } }""");
        try
        {
            ExtensionCompat.Apply(dir);
            ExtensionCompat.Apply(dir);
            Assert.Equal(ExtensionCompat.WrapperFileName, Worker(dir));
            Assert.Contains("\"./bg.js\"", File.ReadAllText(Path.Combine(dir, ExtensionCompat.WrapperFileName)));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("importScripts('echo-compat.js', 'js/bg.js');", "")]
    [InlineData("import './echo-compat.js';\nimport './js/bg.js';", ", \"type\": \"module\"")]
    public void WrapperOfOlderVersion_MovesNextToTheOriginal(string oldWrapper, string type)
    {
        string dir = NewExtension($$"""{ "manifest_version": 3, "background": { "service_worker": "echo-service-worker.js"{{type}} } }""");
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "js"));
            File.WriteAllText(Path.Combine(dir, ExtensionCompat.WrapperFileName), oldWrapper);
            File.WriteAllText(Path.Combine(dir, ExtensionCompat.RegisteredMarkerFileName), "");

            Assert.True(ExtensionCompat.Apply(dir));
            Assert.Equal("js/" + ExtensionCompat.WrapperFileName, Worker(dir));
            Assert.Contains("\"./bg.js\"", File.ReadAllText(Path.Combine(dir, "js", ExtensionCompat.WrapperFileName)));
            Assert.False(File.Exists(Path.Combine(dir, ExtensionCompat.WrapperFileName)));
            Assert.True(ExtensionCompat.NeedsServiceWorkerRefresh(dir));

            // Danach bleibt alles, wie es ist
            ExtensionCompat.MarkServiceWorkerRegistered(dir);
            Assert.True(ExtensionCompat.Apply(dir));
            Assert.False(ExtensionCompat.NeedsServiceWorkerRefresh(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void WrapperMove_InterruptedByLockedManifest_SucceedsNextTime()
    {
        string dir = NewExtension("""{ "manifest_version": 3, "background": { "service_worker": "echo-service-worker.js" } }""");
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "js"));
            File.WriteAllText(Path.Combine(dir, ExtensionCompat.WrapperFileName), "importScripts('echo-compat.js', 'js/bg.js');");

            using (new FileStream(Path.Combine(dir, "manifest.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.False(ExtensionCompat.Apply(dir));
            }
            Assert.True(File.Exists(Path.Combine(dir, Worker(dir)))); // läuft bis dahin mit dem alten Wrapper weiter

            Assert.True(ExtensionCompat.Apply(dir));
            Assert.Equal("js/" + ExtensionCompat.WrapperFileName, Worker(dir));
            Assert.Contains("\"./bg.js\"", File.ReadAllText(Path.Combine(dir, "js", ExtensionCompat.WrapperFileName)));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("importScripts('echo-compat.js', 'js/echo-service-worker.js');", "")]
    [InlineData("import './echo-compat.js';\nimport './js/echo-service-worker.js';", ", \"type\": \"module\"")]
    public void WrapperAroundOurWrapper_AfterReturnFromOlderVersion_KeepsTheOriginal(string oldWrapper, string type)
    {
        string dir = NewExtension($$"""{ "manifest_version": 3, "background": { "service_worker": "js/bg.js"{{type}} } }""");
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "js"));
            Assert.True(ExtensionCompat.Apply(dir));

            // Das macht 1.3.1 daraus
            string manifest = Path.Combine(dir, "manifest.json");
            File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("js/" + ExtensionCompat.WrapperFileName, ExtensionCompat.WrapperFileName));
            File.WriteAllText(Path.Combine(dir, ExtensionCompat.WrapperFileName), oldWrapper);

            Assert.True(ExtensionCompat.Apply(dir));
            Assert.Equal("js/" + ExtensionCompat.WrapperFileName, Worker(dir));
            Assert.Contains("\"./bg.js\"", File.ReadAllText(Path.Combine(dir, "js", ExtensionCompat.WrapperFileName)));
            Assert.False(File.Exists(Path.Combine(dir, ExtensionCompat.WrapperFileName)));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("../../outside/bg.js")]
    [InlineData("C:/Windows/bg.js")]
    public void WorkerOutsideTheExtension_IsLeftAlone(string worker)
    {
        string dir = NewExtension($$"""{ "manifest_version": 3, "background": { "service_worker": "{{worker}}" } }""");
        try
        {
            Assert.False(ExtensionCompat.Apply(dir));
            Assert.Equal(worker, Worker(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ServiceWorkerRefresh_NeededOnceAfterSwitchingToWrapper()
    {
        string dir = NewExtension("""{ "manifest_version": 3, "background": { "service_worker": "bg.js" } }""");
        try
        {
            Assert.False(ExtensionCompat.NeedsServiceWorkerRefresh(dir));

            ExtensionCompat.Apply(dir);
            Assert.True(ExtensionCompat.NeedsServiceWorkerRefresh(dir));

            ExtensionCompat.MarkServiceWorkerRegistered(dir);
            Assert.False(ExtensionCompat.NeedsServiceWorkerRefresh(dir));

            // Weitere Starts ändern das Manifest nicht mehr – kein erneutes Aus- und Einschalten
            ExtensionCompat.Apply(dir);
            Assert.False(ExtensionCompat.NeedsServiceWorkerRefresh(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void MarkServiceWorkerRegistered_WithoutWrapper_WritesNothing()
    {
        string dir = NewExtension("""{ "manifest_version": 3, "name": "eigener Ordner" }""");
        try
        {
            ExtensionCompat.MarkServiceWorkerRegistered(dir);
            Assert.False(File.Exists(Path.Combine(dir, ExtensionCompat.RegisteredMarkerFileName)));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("""{ "manifest_version": 3, "name": "nur Inhaltsskripte" }""")]
    public void WithoutServiceWorker_NothingChanges(string manifest)
    {
        string dir = NewExtension(manifest);
        try
        {
            Assert.False(ExtensionCompat.Apply(dir));
            Assert.Equal(manifest, File.ReadAllText(Path.Combine(dir, "manifest.json")));
            Assert.False(File.Exists(Path.Combine(dir, ExtensionCompat.WrapperFileName)));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ManifestWithCommentsAndTrailingCommas_IsAccepted()
    {
        string dir = NewExtension("""
            {
              // Chrome erlaubt Kommentare im Manifest
              "manifest_version": 3,
              "background": { "service_worker": "bg.js", },
            }
            """);
        try
        {
            Assert.True(ExtensionCompat.Apply(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>Manifest V2: Das Skript steht vor den Skripten der Hintergrundseite, auch nach mehrmaligem Anwenden.</summary>
    [Fact]
    public void BackgroundPage_LoadsCompatFirst()
    {
        string dir = NewExtension("""{ "manifest_version": 2, "background": { "scripts": [ "a.js", "b.js" ] } }""");
        try
        {
            Assert.True(ExtensionCompat.Apply(dir));
            Assert.True(ExtensionCompat.Apply(dir));
            var scripts = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "manifest.json"))).RootElement.GetProperty("background").GetProperty("scripts");
            Assert.Equal(new[] { ExtensionCompat.CompatFileName, "a.js", "b.js" }, scripts.EnumerateArray().Select(e => e.GetString()));
            Assert.False(ExtensionCompat.NeedsServiceWorkerRefresh(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>Für Chrome und Firefox gebaut: Chromium nimmt den Service Worker, also muss die Schicht dort hinein.</summary>
    [Fact]
    public void ServiceWorkerWinsOverScripts()
    {
        string dir = NewExtension("""{ "manifest_version": 3, "background": { "service_worker": "bg.js", "scripts": [ "bg.js" ] } }""");
        try
        {
            Assert.True(ExtensionCompat.Apply(dir));
            Assert.Equal(ExtensionCompat.WrapperFileName, Worker(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>Neue Fassung der Schicht: WebView2 muss den Hintergrunddienst einmal neu registrieren.</summary>
    [Fact]
    public void ChangedScript_NeedsRefreshAgain()
    {
        string dir = NewExtension("""{ "manifest_version": 3, "background": { "service_worker": "bg.js" } }""");
        try
        {
            ExtensionCompat.Apply(dir);
            ExtensionCompat.MarkServiceWorkerRegistered(dir);
            File.WriteAllText(Path.Combine(dir, ExtensionCompat.CompatFileName), "// Stand einer älteren Version von Echo");

            Assert.True(ExtensionCompat.Apply(dir));
            Assert.Equal(ExtensionCompat.CompatScript, File.ReadAllText(Path.Combine(dir, ExtensionCompat.CompatFileName)));
            Assert.True(ExtensionCompat.NeedsServiceWorkerRefresh(dir));
        }
        finally { Directory.Delete(dir, true); }
    }
}
