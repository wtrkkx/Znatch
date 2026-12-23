#if DEBUG
using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace Znatch;

// --smoke-looks youtube: the script on pages made here, served as if from youtube.com
// --smoke-looks youtube-off1…6 / youtube-on1…6: real films with ads allowed / blocked
public partial class MainWindow
{
    static readonly string[] Films = ["https://www.youtube.com/watch?v=tOXPEN93fu0", "https://www.youtube.com/watch?v=9bZkp7q19f0", "https://www.youtube.com/watch?v=kJQP7kiw5Fk",
        "https://www.youtube.com/watch?v=9bZkp7q19f0&t=100", "https://www.youtube.com/watch?v=kJQP7kiw5Fk&list=RDkJQP7kiw5Fk", "https://www.youtube.com/results?search_query=news+live&sp=EgJAAQ%253D%253D"];

    const string YtRest = """
        (()=>{const p=document.querySelector('#movie_player');const r=p?.getPlayerResponse?.()||{};return 'REST '+JSON.stringify({q:p?.getAvailableQualityLevels?.(),now:p?.getPlaybackQuality?.(),
        formats:r.streamingData?.adaptiveFormats?.length,captions:r.captions?.playerCaptionsTracklistRenderer?.captionTracks?.length||0,track:Object.keys(r.playbackTracking||{}).length,
        history:!!r.playbackTracking?.videostatsPlaybackUrl,storyboard:!!r.storyboards,chapters:document.querySelectorAll('.ytp-chapter-hover-container').length,list:p?.getPlaylistId?.()||'',playlist:p?.getPlaylist?.()?.length||0})})()
        """;

    const string YtSeen = """
        (()=>{const p=document.querySelector('#movie_player'),v=p?.querySelector('video');let r={};try{r=p.getPlayerResponse()||{}}catch(_){}
        const shown=q=>[...document.querySelectorAll(q)].filter(e=>e.getClientRects().length).length;
        return JSON.stringify({ad:!!p?.classList.contains('ad-showing'),t:+(v?.currentTime??-1).toFixed(1),dur:+(v?.duration||0).toFixed(0),film:+(r.videoDetails?.lengthSeconds||0),
        ready:v?.readyState??-1,paused:v?.paused??null,entries:(r.adPlacements?.length||0)+(r.adSlots?.length||0),status:r.playabilityStatus?.status||'',id:r.videoDetails?.videoId||'',
        tiles:shown('ytd-ad-slot-renderer,ytd-companion-slot-renderer,#player-ads,ytd-engagement-panel-section-list-renderer[target-id="engagement-panel-ads"]'),
        wall:!!document.querySelector('ytd-enforcement-message-view-model'),note:!!document.querySelector('#zn-yt-wait'),error:document.querySelector('.ytp-error')?.innerText?.slice(0,80)||''})})()
        """;

    async Task YouTubeCheck(string part, Action<string, bool> Check, Action<string> Note)
    {
        await AdBlock.LoadAsync();
        async Task<string> Js(Tab t, string js) => t.View?.CoreWebView2 is { } c ? JsonSerializer.Deserialize<JsonElement>(await c.ExecuteScriptAsync(js)).ToString() : "";
        if (part.Length == 0) { await YouTubeLocal(Check, Js); return; }

        bool on = part.StartsWith("on"); // on1…on6, off1…off6: one film each, so they run side by side
        S.AdBlock = on;
        foreach (var film in new[] { Films[part[^1] - '1'] })
        {
            var url = film; var t = Open(url);
            if (url.Contains("/results")) // the first broadcast on now
            {
                for (int k = 0; k < 40 && !url.Contains("v="); k++) { await Task.Delay(300); url = await Js(t, "document.querySelector('ytd-video-renderer a#thumbnail[href*=\"/watch?v=\"]')?.href||''"); }
                Close(t); t = Open(url);
            }
            await Until(() => t.View?.CoreWebView2 != null && !t.Loading, 12000);
            var id = url.Contains("v=") ? url.Split("v=")[1][..11] : "";
            JsonElement last = default; int ads = 0, tiles = 0, entries = 0; double start = -1; bool noted = false; var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < (on ? 34 : 12))
            {
                last = JsonDocument.Parse(await Js(t, YtSeen) is { Length: > 2 } s ? s : "{}").RootElement;
                if (last.TryGetProperty("ad", out var ad))
                {
                    if (ad.GetBoolean()) ads++;
                    tiles = Math.Max(tiles, last.GetProperty("tiles").GetInt32()); entries = Math.Max(entries, last.GetProperty("entries").GetInt32());
                    if (start < 0 && !ad.GetBoolean() && last.GetProperty("t").GetDouble() > 0.3) start = clock.Elapsed.TotalSeconds;
                    if (last.GetProperty("ready").GetInt32() < 2) start = -1; // it only flashed up
                    noted |= last.GetProperty("note").GetBoolean();
                }
                if (on && start >= 0 && clock.Elapsed.TotalSeconds > start + 3) break;
                await Task.Delay(250);
            }
            Note($"INFO {part} {id}: ad seen {ads}x, entries {entries}, tiles {tiles}, film starts after {start:0.0}s, note shown {noted}, now {last}");
            if (on) Check($"{id}: the note is gone once the film plays", !last.GetProperty("note").GetBoolean());
            using (var f = File.Create(Path.Combine(Store.Dir, $"yt-{part}-{id}.png"))) await t.View!.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, f);
            if (on) Check($"{id}: no ads, the film plays", ads == 0 && entries == 0 && tiles == 0 && start >= 0);

            Note("INFO " + await Js(t, YtRest));
            if (on && url.Contains("&t=")) Check("a link with a start time starts there", last.GetProperty("t").GetDouble() >= 100);
            if (on && url.Contains("&list=")) { await Task.Delay(1000); Check("the playlist stays", (await Js(t, YtRest)).Contains("\"list\":\"RD")); }
            if (film != url) { Check("it is a broadcast", await Js(t, "document.querySelector('#movie_player').getVideoData().isLive") == "True"); Close(t); return; }
            // the next film, without loading the page again
            var went = await Js(t, "(()=>{const a=[...document.querySelectorAll('#related a[href*=\"/watch?v=\"],#secondary a[href*=\"/watch?v=\"]')].find(a=>!a.href.includes('" + id + "')&&!a.closest('ytd-ad-slot-renderer'));a?.click();return a?.href||''})()");
            ads = entries = 0; start = -1; noted = false; clock.Restart();
            while (went.Length > 0 && clock.Elapsed.TotalSeconds < (on ? 38 : 10))
            {
                last = JsonDocument.Parse(await Js(t, YtSeen) is { Length: > 2 } s ? s : "{}").RootElement;
                if (last.TryGetProperty("id", out var now) && now.GetString() != id)
                {
                    if (last.GetProperty("ad").GetBoolean()) ads++;
                    entries = Math.Max(entries, last.GetProperty("entries").GetInt32());
                    if (start < 0 && !last.GetProperty("ad").GetBoolean() && last.GetProperty("t").GetDouble() > 0.3) start = clock.Elapsed.TotalSeconds;
                    if (last.GetProperty("ready").GetInt32() < 2) start = -1; // it only flashed up
                    noted |= last.GetProperty("note").GetBoolean();
                }
                if (on && start >= 0 && clock.Elapsed.TotalSeconds > start + 3) break;
                await Task.Delay(250);
            }
            Note($"INFO {part} {id} → {went}: ad seen {ads}x, entries {entries}, starts after {start:0.0}s, note {noted}, now {last}");
            Note("INFO " + await Js(t, YtRest));
            if (on && went.Contains("list=")) { await Task.Delay(1000); Check("the playlist clicked next stays", (await Js(t, YtRest)).Contains("\"list\":\"RD")); }
            if (on && went.Length > 0) Check($"{id}: the film clicked next has none either", ads == 0 && entries == 0 && start >= 0);
            Close(t);
        }
    }

    async Task YouTubeLocal(Action<string, bool> Check, Func<Tab, string, Task<string>> Js)
    {
        var dir = Directory.CreateDirectory(Path.Combine(Store.Dir, "yt")).FullName;
        const string data = "{\"adPlacements\":[1],\"adSlots\":[1],\"playerAds\":[1],\"videoDetails\":{\"lengthSeconds\":\"200\"}}";
        File.WriteAllText(Path.Combine(dir, "player.json"), "{\"playerResponse\":" + data + ",\"title\":\"x\"}");
        File.WriteAllText(Path.Combine(dir, "reel.json"), "{\"entries\":[{\"command\":{\"reelWatchEndpoint\":{\"videoId\":\"a\"}}},{\"command\":{\"reelWatchEndpoint\":{\"adClientParams\":{\"isAd\":true}}}}]}");
        File.WriteAllText(Path.Combine(dir, "i.html"), $$$"""
            <!doctype html><title>yt</title><body><script>var ytInitialPlayerResponse = {{{data}}};</script>
            <ytd-ad-slot-renderer id=tile style="display:block">ad</ytd-ad-slot-renderer><p id=film style="display:block">film</p>
            <div class="html5-video-player" id=p><video></video><button class="ytp-skip-ad-button">Pomiń</button></div>
            <script>window.skipped=0;const p=document.getElementById('p'),v=p.querySelector('video');document.querySelector('button').onclick=()=>skipped++;
            let at=0,len=30;Object.defineProperty(v,'duration',{get:()=>len});Object.defineProperty(v,'currentTime',{get:()=>at,set:x=>{at=x}});p.getPlayerResponse=()=>ytInitialPlayerResponse;
            const keys=o=>['adPlacements','adSlots','playerAds'].filter(k=>k in o).length;
            window.run=async()=>JSON.stringify({page:keys(ytInitialPlayerResponse),kept:ytInitialPlayerResponse.videoDetails.lengthSeconds,parse:keys(JSON.parse('{{{data}}}')),
              fetched:await fetch('/player.json').then(r=>r.json()).then(o=>keys(o.playerResponse)+o.title),reel:await fetch('/reel.json').then(r=>r.json()).then(o=>o.entries.length),
              tile:getComputedStyle(tile).display,film:getComputedStyle(film).display,plain:JSON.stringify(JSON.parse('[1,null,"a",{"b":2}]')),bad:(()=>{try{JSON.parse('{')}catch(e){return e.name}})()})</script>
            """);
        async Task<Tab> Load(string host)
        {
            var t = Open("about:blank");
            await Until(() => t.View?.CoreWebView2 != null && !t.Loading, 8000); await Task.Delay(800); // the blank page is really there
            t.View!.CoreWebView2.SetVirtualHostNameToFolderMapping(host, dir, CoreWebView2HostResourceAccessKind.Allow);
            t.View.CoreWebView2.Navigate($"https://{host}/i.html");
            await Until(() => t is { Loading: false, Title: "yt" }, 8000); await Task.Delay(300);
            return t;
        }
        async Task<string> Run(Tab t) { await Js(t, "run().then(x=>window.out=x),0"); await Task.Delay(400); return await Js(t, "window.out"); }

        var a = await Load("znatch-test.youtube.com");
        var got = await Run(a);
        Check($"the player's data has no ads, everything else stays ({got})", got == """{"page":0,"kept":"200","parse":0,"fetched":"0x","reel":1,"tile":"none","film":"block","plain":"[1,null,\"a\",{\"b\":2}]","bad":"SyntaxError"}""");
        await Js(a, "p.classList.add('ad-showing'),0"); await Task.Delay(700);
        Check("an ad that comes through is muted, ended and skipped", await Js(a, "[v.muted,v.currentTime,skipped>0].join()") == "true,30,true");
        await Js(a, "p.classList.remove('ad-showing'),0"); await Task.Delay(500);
        Check("the sound comes back for the film", await Js(a, "v.muted") is "False" or "false");
        await Js(a, "len=230,at=1,p.classList.add('ad-showing'),0"); await Task.Delay(700);
        Check("an ad joined to the film doesn't skip the film", await Js(a, "v.currentTime") == "1");
        Close(a);
        S.AdBlockOff.Add("znatch-test.youtube.com");
        var b = await Load("znatch-test.youtube.com"); got = await Run(b);
        Check($"ads allowed on the site: nothing is touched ({got})", got.Contains("\"page\":3") && got.Contains("\"tile\":\"block\"") && got.Contains("\"reel\":2"));
        S.AdBlockOff.Clear(); UpdateCosmetics(); b.View!.CoreWebView2.Reload(); await Task.Delay(1200); got = await Run(b);
        Check("blocked again: from the first load on", got.Contains("\"page\":0") && got.Contains("\"tile\":\"none\""));
        await Js(b, "document.getElementById('p').id='movie_player',0"); await Task.Delay(2300);
        Check("while YouTube holds the film back, the player says why", (await Js(b, "document.getElementById('zn-yt-wait')?.textContent||''")).StartsWith("Reklama zablokowana"));
        S.AdBlockOff.Add("znatch-test.youtube.com"); UpdateCosmetics(); b.View!.CoreWebView2.Reload(); await Task.Delay(1200); got = await Run(b);
        Check("allowed again: from the first load on", got.Contains("\"page\":3") && got.Contains("\"tile\":\"block\""));
        Close(b); S.AdBlockOff.Clear();
        var o = await Load("znatch-test.example"); got = await Run(o);
        Check($"other sites aren't touched ({got})", got.Contains("\"page\":3") && got.Contains("\"parse\":3"));
        Close(o);
    }
}
#endif
