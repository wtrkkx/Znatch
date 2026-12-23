#if DEBUG
using System.IO;

namespace Znatch;

// "--smoke-looks tabs": which tab you land on when one closes, and tabs that only downloaded a file.
public partial class MainWindow
{
    async Task TabsCheck(Tab page, Action<string, bool> Check)
    {
        S.AskBubble = false;
        const string site = "https://example.com/";

        // closing goes back to the tab you were on before, not to the neighbour; the same with tabs on the left and on top
        foreach (bool top in new[] { false, true })
        {
            if (S.TopTabs != top) { ToggleLayout(); await Task.Delay(500); }
            var row = Enumerable.Range(1, 4).Select(i => new Tab { Url = site + "?k" + i, Title = "k" + i }).ToArray();
            foreach (var x in row) _tabs.Add(x);
            string where = top ? "top" : "left";
            Activate(page); Activate(row[0]); Activate(row[3]); Activate(row[1]);
            Close(row[1]);
            Check($"{where}: closing a tab goes back to the previous one ({_active?.Title})", _active == row[3]);
            Close(row[3]);
            Check($"{where}: closing that one goes to the one before it ({_active?.Title})", _active == row[0]);
            Activate(row[2]); Activate(row[0]); Close(row[2]);
            Check($"{where}: closing a tab in the background changes nothing", _active == row[0]);
            Close(row[0]);
            Check($"{where}: a tab closed in the meantime is skipped ({_active?.Title})", _active == page);
        }
        if (S.TopTabs) { ToggleLayout(); await Task.Delay(500); }

        // a file sent slowly, so the tab goes while it is still coming down
        var server = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); server.Start();
        var finish = new TaskCompletionSource();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                var c = await server.AcceptTcpClientAsync();
                _ = Task.Run(async () => // the engine opens spare connections: one mustn't hold up the next
                {
                    using var _ = c;
                    var s = c.GetStream();
                    var r = new StreamReader(s, leaveOpen: true);
                    var first = await r.ReadLineAsync() ?? "";
                    while (await r.ReadLineAsync() is { Length: > 0 }) { }
                    if (!first.Contains("/plik")) { await s.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: 25\r\nConnection: close\r\n\r\n<title>Pobieranie</title>"u8.ToArray()); return; }
                    await s.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Disposition: attachment; filename=program.bin\r\nContent-Length: 400000\r\nConnection: close\r\n\r\n"u8.ToArray());
                    await s.WriteAsync(new byte[200000]);
                    await finish.Task;
                    await s.WriteAsync(new byte[200000]);
                });
            }
        });
        var from = $"http://127.0.0.1:{((System.Net.IPEndPoint)server.LocalEndpoint).Port}/";
        var home = Open(from);
        await Until(() => home is { Loading: false, Title: "Pobieranie" });
        home.View!.CoreWebView2.Profile.DefaultDownloadFolderPath = Store.Dir;
        _tabs.Add(new Tab { Url = site + "?sasiad", Title = "sąsiad" }); // the neighbour it mustn't land on
        int closed = _closed.Count;

        // a link straight to an installer, opened as a tab of its own
        var link = Open(from + "plik");
        Check("a tab that only downloads a file closes itself", await Until(() => link.Closing));
        Check($"…and you are back on the previous tab ({_active?.Title})", _active == home);
        Check("…and Ctrl+Shift+T doesn't bring it back to download again", _closed.Count == closed);
        var file = _dls.FirstOrDefault();
        Check($"…while the download goes on ({file?.Status})", file?.Running == true);
        finish.SetResult();
        Check($"…and the file arrives whole ({file?.Status})", file != null && await Until(() => file.Done, 10000) && new FileInfo(file.File).Length == 400000);

        // the address of a file typed on the start screen
        int before = _dls.Count;
        var start = OpenStart(); await Task.Delay(300);
        GoFromStart(from + "plik2");
        Check("a file from the start screen: the tab closes, you are back", await Until(() => start.Closing && _dls.Count == before + 1) && _active == home);

        // a link on a page that opens the file in a new tab (target=_blank)
        before = _dls.Count; closed = _closed.Count;
        int tabs = Ordered().Count;
        await home.View!.CoreWebView2.CallDevToolsProtocolMethodAsync("Runtime.evaluate", """{"expression":"(()=>{const a=document.createElement('a');a.href='/plik4';a.target='_blank';document.body.append(a);a.click()})()","userGesture":true}""");
        await Until(() => _dls.Count == before + 1); await Task.Delay(700);
        Check($"a link that opens the file in a new tab: only the download is left ({_dls.Count - before}, {Ordered().Count - tabs})",
              _dls.Count == before + 1 && Ordered().Count == tabs && _active == home && _closed.Count == closed);

        // a page you were reading stays when it hands you a file
        before = _dls.Count;
        await home.View!.CoreWebView2.ExecuteScriptAsync("location.href='/plik3'");
        await Until(() => _dls.Count == before + 1); await Task.Delay(700);
        Check("a page with a download link stays open", _dls.Count == before + 1 && !home.Closing && _active == home);
        server.Stop();
        ShowDownloads(false);
    }
}
#endif
