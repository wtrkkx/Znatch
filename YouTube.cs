namespace Znatch;

// YouTube serves its ads from the same addresses as the films, so blocking by domain never sees them. This runs in
// YouTube's pages before their own scripts: it takes the ad entries out of what the player is told to play, hides
// sponsored tiles, and skips an ad that comes through anyway. Added and removed together with the ad-hiding styles,
// so "Blokuj reklamy" for one site or everywhere switches it too.
public static class YouTube
{
    public const string Script = """
        (()=>{
        if(!/(^|\.)(youtube|youtube-nocookie|youtubekids)\.com$/.test(location.hostname))return;
        const ads=['adPlacements','adSlots','playerAds','adBreakHeartbeatParams'];
        let cut=-1e9; // when ads were last taken out
        const strip=o=>{for(const k of ads)if(k in o){if(o[k]?.length)cut=performance.now();delete o[k]}};
        const isAd=e=>e?.command?.reelWatchEndpoint?.adClientParams?.isAd; // an ad among the Shorts
        const clean=o=>{
          try{
            if(!o||typeof o!=='object')return o;
            for(const x of Array.isArray(o)?o:[o]){
              if(!x||typeof x!=='object')continue;
              strip(x);
              const inner=[x.playerResponse,x.endpoint?.watchEndpoint?.unserializedPrefetchData?.playerResponse];
              for(const p of inner)if(p&&typeof p==='object')strip(p);
              for(const h of [x,x.reelWatchSequenceResponse])
                if(Array.isArray(h?.entries)&&h.entries.some(isAd))h.entries=h.entries.filter(e=>!isAd(e));
            }
          }catch(_){}
          return o;
        };
        // the first film's data is written into the page, the next ones are fetched
        for(const name of ['ytInitialPlayerResponse','playerResponse']){
          let v=clean(window[name]);
          try{Object.defineProperty(window,name,{configurable:true,enumerable:true,get:()=>v,set:x=>{v=clean(x)}})}catch(_){}
        }
        const parse=JSON.parse;
        JSON.parse=function(...a){return clean(parse.apply(this,a))};
        const json=Response.prototype.json;
        Response.prototype.json=function(...a){return json.apply(this,a).then(clean)};

        // YouTube holds a film back for about as long as its cut-out ad would have taken. Asked for in one of these ways
        // (as uBlock Origin does it) it sends no ads and doesn't wait. A way it refuses is given up for the next one;
        // when all are, the film is asked for as usual and waited for.
        const ways=[o=>{o.params='eAFgAQ'},o=>{o.params='oAEBogYBLg'},o=>{o.context.client.clientScreen='CHANNEL'}];
        let way=0,asked='',at=0,listed=true;
        const str=JSON.stringify;
        JSON.stringify=function(o,...a){
          try{
            const c=asked&&ways[way]&&o?.attestationRequest&&o.context?.client?.clientName==='WEB'&&o.playbackContext?.contentPlaybackContext;
            if(c){ways[way](o);c.referer=(c.referer||location.href).replace(/(#reloadxhr)?$/,'#reloadxhr')}
          }catch(_){}
          return str.call(this,o,...a);
        };
        const again=()=>{
          if(location.hostname!=='www.youtube.com'||location.pathname!=='/watch')return;
          const p=document.querySelector('#movie_player'),v=p?.querySelector('video');
          if(!v||!p.loadVideoById||p.classList.contains('ad-showing'))return;
          let r;try{r=p.getPlayerResponse()}catch(_){}
          const id=r?.videoDetails?.videoId,no=r?.playabilityStatus?.status==='UNPLAYABLE';
          if(!id||new URLSearchParams(location.search).get('v')!==id)return;
          if(asked===id){
            if(no&&way<ways.length){way++;listed=false;p.loadVideoById(id,at)}
            else if(!listed&&v.readyState>1){
              // loading a film by itself makes the player forget the playlist it belongs to
              listed=true;
              if(location.search.includes('list=')&&!p.getPlaylistId?.()){
                const m=document.querySelector('yt-playlist-manager'),l=m?.getPlaylistData?.();
                if(l){m.setPlaylistData?.(l);m.setPlayerPlaybackControlData?.({playlistPanelRenderer:l})}
              }
            }
            return;
          }
          const from=+r.playerConfig?.playbackStartConfig?.startSeconds||0;
          // only a film that is being held back and hasn't begun
          if(no||way>=ways.length||v.readyState>1||v.currentTime>from+1||performance.now()-cut>60000)return;
          at=from;asked=id;listed=false;p.loadVideoById(id,at);
        };

        const css=`ytd-ad-slot-renderer,ytd-in-feed-ad-layout-renderer,ytd-banner-promo-renderer,ytd-search-pyv-renderer,
          ytd-companion-slot-renderer,ytd-promoted-sparkles-web-renderer,ytd-promoted-video-renderer,ytd-display-ad-renderer,
          ytd-player-legacy-desktop-watch-ads-renderer,ytd-action-companion-ad-renderer,ytd-statement-banner-renderer,
          ytd-rich-item-renderer:has(ytd-ad-slot-renderer),ytd-rich-section-renderer:has(ytd-statement-banner-renderer),
          ytd-reel-video-renderer:has(ytd-ad-slot-renderer),
          ytd-engagement-panel-section-list-renderer[target-id="engagement-panel-ads"],#player-ads,#masthead-ad,
          .ytp-ad-overlay-container,.ytp-ad-image-overlay,ad-slot-renderer,ytm-companion-slot,ytm-promoted-sparkles-web-renderer,
          ytm-rich-item-renderer:has(ad-slot-renderer),ytmusic-statement-banner-renderer{display:none!important}`;
        const style=()=>{const s=document.createElement('style');s.textContent=css;(document.head||document.documentElement).appendChild(s)};
        if(document.documentElement)style();else document.addEventListener('DOMContentLoaded',style,{once:true});

        // one that comes through: silent, to its end, "skip" pressed. The sound you had comes back after it.
        let muted=null;
        const skip=()=>{
          const p=document.querySelector('.html5-video-player.ad-showing'),v=p?.querySelector('video');
          if(!v){if(muted){muted.muted=false;muted=null}return}
          if(!v.muted){v.muted=true;muted=v}
          // an ad joined to the film is as long as both: going to its end would skip the film
          let film=0;try{film=+p.getPlayerResponse().videoDetails.lengthSeconds}catch(_){}
          if(isFinite(v.duration)&&v.duration>0&&film>0&&v.duration<film-1&&v.currentTime<v.duration-.2)v.currentTime=v.duration;
          p.querySelector('.ytp-skip-ad-button,.ytp-ad-skip-button-modern,.ytp-ad-skip-button')?.click();
        };
        // still held back: say so instead of a black player
        let since=0,note;
        const wait=()=>{
          const p=document.querySelector('#movie_player'),v=p?.querySelector('video'),now=performance.now();
          const held=v&&v.readyState<2&&!v.ended&&now-cut<60000&&!p.querySelector('.ytp-error')&&!p.classList.contains('ad-showing')&&p.getClientRects().length;
          if(!held){since=0;note?.remove();return}
          since||=now;
          if(now-since<1500||note?.isConnected)return;
          note=document.createElement('div');note.id='zn-yt-wait';
          note.textContent='Reklama zablokowana. YouTube wstrzymuje film jeszcze przez chwilę…';
          note.style.cssText='position:absolute;left:0;right:0;bottom:22%;margin:auto;width:fit-content;max-width:80%;padding:10px 16px;border-radius:10px;background:rgba(20,20,20,.88);color:#fff;font:14px "Segoe UI",sans-serif;text-align:center;z-index:70;pointer-events:none';
          p.appendChild(note);
        };
        setInterval(()=>{skip();again();wait()},250);
        })()
        """;
}
