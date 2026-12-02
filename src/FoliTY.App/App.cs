/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 *
 * Free for noncommercial use under the PolyForm Noncommercial License 1.0.0 (LICENSES/PolyForm-Noncommercial-1.0.0.txt):
 * personal use, study, education, non-profit organizations and government. Other uses of this source code need written
 * permission from TYStudio: tystudiojp@gmail.com. (The FoliTY app itself is free for everyone, commercial use included.)
 */
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;

namespace FoliTY.App;

public sealed class App : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        var kit = Ui.Kit.Styles();
        Styles.Add(kit);
        // A new language may need another font: swap in the styles made for it.
        Ui.T.Changed += () =>
        {
            var next = Ui.Kit.Styles();
            Styles[Styles.IndexOf(kit)] = next;
            kit = next;
        };
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (desktop.Args is ["--selftest", var file, var outDir, ..])
            {
                SelfTest.Run(desktop, file, outDir);
                base.OnFrameworkInitializationCompleted();
                return;
            }
            var window = new MainWindow();
            desktop.MainWindow = window;
            // An unexpected error must not take the person's work with it: keep a copy, offer a report, carry on.
            Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                e.Handled = true;
                window.Rescue(e.Exception);
            };
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                e.SetObserved();
                Avalonia.Threading.Dispatcher.UIThread.Post(() => window.Rescue(e.Exception));
            };
            if (desktop.Args is { Length: > 0 } args && File.Exists(args[0])) window.TryLoad(args[0]);
        }
        base.OnFrameworkInitializationCompleted();
    }
}

public static class Program
{
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}
