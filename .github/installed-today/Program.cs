using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Haoduoyu.OriginalUi;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        string installed = Environment.GetEnvironmentVariable("INSTALLED_APP");
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", installed + Path.DirectorySeparatorChar);
        AssemblyLoadContext.Default.Resolving += (context, name) => {
            var path = Path.Combine(installed, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
        NativeLibrary.Load(Path.Combine(installed, "WebView2Loader.dll"));
        return ExerciseInstalledWindow();
    }

    private static int ExerciseInstalledWindow()
    {
        var app = new App();
        app.InitializeComponent();
        app.Dispatcher.InvokeAsync(async () => {
            try {
                var deadline = DateTime.UtcNow.AddSeconds(90);
                while (app.MainWindow is not OriginalUiWindow && DateTime.UtcNow < deadline)
                    await Task.Delay(250);
                var window = (OriginalUiWindow)app.MainWindow;
                await window.Ready.WaitAsync(TimeSpan.FromSeconds(60));
                var core = window.Core;
                core.AddWebResourceRequestedFilter("*", Microsoft.Web.WebView2.Core.CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += (_, e) => {
                    if (e.Request.Method is not ("GET" or "HEAD" or "OPTIONS"))
                        e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Read-only smoke", "");
                };
                async Task WaitFor(string predicate, string label) {
                    var stop = DateTime.UtcNow.AddSeconds(60);
                    while (DateTime.UtcNow < stop) {
                        if (await core.ExecuteScriptAsync("location.origin==='https://haoduoyu.xyz' && (" + predicate + ")") == "true")
                            return;
                        await Task.Delay(400);
                    }
                    throw new TimeoutException(label);
                }
                await WaitFor("!!document.querySelector('a[data-nav=todos]')", "daily navigation");
                await core.ExecuteScriptAsync("document.querySelector('a[data-nav=todos]').click()");
                await WaitFor("""
                    document.querySelector('#todo-form')?.dataset.date === new Date(Date.now()+8*3600000).toISOString().slice(0,10)
                    && document.querySelector('#todo-text')?.placeholder === '今天想完成什么？'
                    && document.querySelector('#todo-text').getBoundingClientRect().height > 0
                    && document.querySelector('[data-action=todo-panel][data-panel=""]')?.getAttribute('aria-current') === 'page'
                    """, "visible Beijing today form");
                Console.WriteLine("PASS installed WebView2 clicked live daily navigation; Today's tab selected, Beijing date and visible composer verified");
                app.Shutdown(0);
            } catch (Exception error) {
                Console.Error.WriteLine("FAIL installed Today probe: " + error.GetType().Name + " " + error.Message);
                app.Shutdown(1);
            }
        });
        return app.Run();
    }
}
