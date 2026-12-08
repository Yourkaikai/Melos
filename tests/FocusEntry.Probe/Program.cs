using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Windows;
using Microsoft.Web.WebView2.Wpf;

namespace Melos.FocusEntry.Probe;

// Disposable desktop fixture. No full application startup, real player, media providers or account.
internal static class Program
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(35);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 1 || args[0] is not ("flight" or "direct"))
            return 64;
        string arm = args[0];
        Environment.SetEnvironmentVariable("MELOS_FOCUS_ENTRY_COMPARE", arm);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            int result = 1;
            try
            {
                var catalog = new MediaSessionCatalog();
                // Keep the snapshot empty without enumerating an actual user's media sessions.
                // Reconnect on a disposed catalog is a documented code-path no-op.
                catalog.Dispose();
                using var media = new MediaSessionService(catalog, new MediaSessionSelectionService(catalog),
                    new MediaSnapshotBuilder(new LyricsService()), [],
                    new MediaSourceActivationService(new MediaSourceProcessResolver()));
                var presentation = SettingsManager.Current.FullPanelPresentation;
                var appearance = SettingsManager.Current.Appearance;
                bool a = await OpenCheckAndClose(arm, media, dismiss: false);
                bool b = await OpenCheckAndClose(arm, media, dismiss: true);
                Require(Equals(presentation, SettingsManager.Current.FullPanelPresentation) &&
                        Equals(appearance, SettingsManager.Current.Appearance), "Focus changed app preferences");
                result = a && b ? 0 : 3; // Fallback is valid app behavior, NOT an A/B success.
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally
            {
                FocusLyricsWindow.CloseCurrent();
                app.Shutdown(result);
            }
        };
        return app.Run();
    }

    private static async Task<bool> OpenCheckAndClose(string arm, MediaSessionService media, bool dismiss)
    {
        var card = new Border { CornerRadius = new CornerRadius(16), Background = Brushes.SteelBlue,
            Child = new TextBlock { Text = "Melos focus comparison", Foreground = Brushes.White, Margin = new Thickness(24) } };
        var source = new Window { Width = 320, Height = 140, Content = card, ShowInTaskbar = false };
        bool sourceClosed = false;
        source.Closed += (_, _) => sourceClosed = true;
        var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.ContentRendered += (_, _) => rendered.TrySetResult();
        source.Show();
        try
        {
            await rendered.Task.WaitAsync(Timeout);
            Require(source.IsVisible && card.IsVisible && card.ActualWidth > 0, "Source not visible");
            bool policyEligible = !SystemParameters.HighContrast && SystemParameters.ClientAreaAnimation;
            using var process = Process.GetCurrentProcess();
            long startBytes = process.PrivateMemorySize64;
            var startCpu = process.TotalProcessorTime;
            int starts = 0, completions = 0;
            var sw = Stopwatch.StartNew();
            FocusFlightTransitionWindow.FlyFromElement(source, card, media,
                Colors.SlateBlue, Colors.SteelBlue, Colors.Teal, Colors.Gold,
                dismissSourceWindow: dismiss, onFlightStarted: () => starts++,
                onFlightCompleted: () => completions++, target: FocusDisplayTarget.Primary);
            bool overlay = FocusFlightTransitionWindow.IsFlightActive &&
                Application.Current.Windows.OfType<FocusFlightTransitionWindow>().Any(w => w.IsVisible);
            Console.WriteLine($"FOCUS_ROUTE arm={arm}; transient={dismiss}; highContrast={SystemParameters.HighContrast}; clientAnimation={SystemParameters.ClientAreaAnimation}; overlay={overlay}");
            if (arm == "direct") Require(!overlay && starts == 0, "Bypass created a flight window");

            await Until(() => Task.FromResult(!FocusFlightTransitionWindow.IsFlightActive && FocusLyricsWindow.IsOpen),
                "Focus did not open or the flight did not finish");
            var focus = Application.Current.Windows.OfType<FocusLyricsWindow>().Single(w => w.IsVisible);
            WebView2? web = null;
            const string ready = """
                (() => location.origin === 'https://focus.melos.example' && location.pathname === '/focus.html' &&
                  !document.hidden && document.querySelector('#stage-viewport')?.getBoundingClientRect().width > 0 &&
                  document.querySelector('.stage-tile') !== null && document.querySelector('#lyric-canvas')?.width > 0)()
                """;
            await Until(async () =>
            {
                web = focus.Content as WebView2 ?? throw new InvalidOperationException("Focus error page replaced WebView2");
                return web.IsVisible && web.CoreWebView2 is not null && await Bool(web, ready);
            }, "WebView2 did not display the initialized local Focus stage");
            long visibleMs = sw.ElapsedMilliseconds;
            process.Refresh();
            long readyBytes = process.PrivateMemorySize64;
            long readyCpuMs = (long)(process.TotalProcessorTime - startCpu).TotalMilliseconds;

            // Same built-in preview input, helper-free page renderer and native close bridge in both arms.
            const string play = """
                (() => { const input = document.querySelector('#custom-lyric-input');
                    input.value = '风过青山'; document.querySelector('#lyric-lab-form').requestSubmit(); return true; })()
                """;
            Require(await Bool(web!, play), "Could not drive the built-in preview");
            const string ink = """
                (() => { const lyric = document.querySelector('#lyric-canvas');
                    if (document.hidden || document.querySelector('#lyric')?.textContent !== '风过青山' ||
                        !lyric?.checkVisibility() || lyric.getBoundingClientRect().height <= 0) return false;
                    const sample = document.createElement('canvas'); sample.width = 144; sample.height = 90;
                    const ctx = sample.getContext('2d'); ctx.drawImage(lyric, 0, 0, sample.width, sample.height);
                    const rgba = ctx.getImageData(0, 0, sample.width, sample.height).data;
                    let pixels = 0; for (let i=3; i<rgba.length; i+=4) if (rgba[i] > 16 && ++pixels >= 3) return true;
                    return false; })()
                """;
            await Until(() => Bool(web!, ink), "Expected lyric and nontransparent ink never appeared together");
            long lyricMs = sw.ElapsedMilliseconds;

            bool actualFlight = overlay && starts == 1 && completions == 1;
            bool actualDirect = !overlay && starts == 0 && completions == 1;
            bool comparable = policyEligible && (arm == "flight" ? actualFlight : actualDirect);
            if (comparable)
                Require(sourceClosed == dismiss && (dismiss || source.IsVisible), "Source-window lifecycle changed");
            if (arm == "direct" && policyEligible && !actualDirect)
                Console.WriteLine("FOCUS_INCONCLUSIVE direct: no completed handoff, source/target may be unsupported");
            int repeats = 0;
            FocusFlightTransitionWindow.FlyFromElement(null, null, media, Colors.Black, Colors.Black,
                Colors.Black, Colors.Black, onFlightCompleted: () => repeats++, target: FocusDisplayTarget.Primary);
            Require(repeats == 1 && !FocusFlightTransitionWindow.IsFlightActive &&
                    ReferenceEquals(focus, Application.Current.Windows.OfType<FocusLyricsWindow>().Single()),
                "Repeat open did not reuse the existing stage");
            try { await web!.ExecuteScriptAsync("document.querySelector('#close').click()").WaitAsync(Timeout); }
            catch (Exception) when (!FocusLyricsWindow.IsOpen) { /* Native bridge already disposed the browser. */ }
            await Until(() => Task.FromResult(!FocusLyricsWindow.IsOpen &&
                !Application.Current.Windows.OfType<FocusLyricsWindow>().Any()), "Native close bridge failed");

            Console.WriteLine("FOCUS_SAMPLE " + JsonSerializer.Serialize(new {
                arm, ordinal = dismiss ? 2 : 1, transientSource = dismiss, policyEligible, actualFlight, actualDirect,
                comparable, starts, completions, sourceClosed, visibleMs, lyricMs, readyCpuMs,
                hostPrivateStartBytes = startBytes, hostPrivateAtReadyBytes = readyBytes, reuse = true, close = true,
                screenWidthDip = SystemParameters.PrimaryScreenWidth, screenHeightDip = SystemParameters.PrimaryScreenHeight
            }));
            return comparable;
        }
        finally
        {
            FocusLyricsWindow.CloseCurrent();
            if (!sourceClosed) source.Close();
        }
    }

    private static async Task<bool> Bool(WebView2 view, string js) =>
        await view.ExecuteScriptAsync(js).WaitAsync(Timeout) == "true";

    private static async Task Until(Func<Task<bool>> condition, string diagnostic)
    {
        var sw = Stopwatch.StartNew();
        do
        {
            if (await condition()) return;
            await Task.Delay(30);
        } while (sw.Elapsed < Timeout);
        throw new TimeoutException(diagnostic);
    }

    private static void Require(bool ok, string diagnostic)
    {
        if (!ok) throw new InvalidOperationException(diagnostic);
    }
}
