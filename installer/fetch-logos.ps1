param([string]$Out)
# One-time fetch of service icons for bundling. Each icon is decoded and re-encoded as PNG
# (never stored as downloaded), so only pixel data ends up in the app.
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force $Out | Out-Null
$raw = Join-Path $Out "_raw"; New-Item -ItemType Directory -Force $raw | Out-Null
$sites = [ordered]@{
  'duckduckgo'='duckduckgo.com'; 'google'='google.com'; 'bing'='bing.com'; 'ecosia'='ecosia.org'; 'wikipedia'='wikipedia.org'
  'brave'='search.brave.com'; 'startpage'='startpage.com'; 'qwant'='qwant.com'; 'mojeek'='mojeek.com'; 'metager'='metager.org'; 'swisscows'='swisscows.com'
  'chatgpt'='chatgpt.com'; 'claude'='claude.ai'; 'gemini'='gemini.google.com'; 'perplexity'='perplexity.ai'; 'copilot'='copilot.microsoft.com'
  'discord'='discord.com'; 'whatsapp'='web.whatsapp.com'; 'messenger'='messenger.com'; 'telegram'='telegram.org'
  'spotify'='open.spotify.com'; 'youtubemusic'='music.youtube.com'; 'tor'='torproject.org'
  'grok'='grok.com'; 'deepseek'='chat.deepseek.com'; 'mistral'='chat.mistral.ai'; 'applemusic'='music.apple.com'; 'twitch'='twitch.tv'
}
$ua = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36'
foreach ($k in $sites.Keys) {
  $h = $sites[$k]; $ok = $false
  foreach ($u in @("https://www.google.com/s2/favicons?domain=$h&sz=128", "https://icons.duckduckgo.com/ip3/$h.ico")) {
    try {
      $f = Join-Path $raw "$k.bin"
      Invoke-WebRequest -Uri $u -OutFile $f -UserAgent $ua -TimeoutSec 15 -UseBasicParsing
      $img = [System.Drawing.Image]::FromFile($f)
      if ($img.Width -lt 24) { $img.Dispose(); continue }   # too small to look good; try the next source
      $png = Join-Path $Out "$k.png"
      $bmp = New-Object System.Drawing.Bitmap $img; $img.Dispose()
      $bmp.Save($png, [System.Drawing.Imaging.ImageFormat]::Png); "{0,-14} {1}x{2}  {3}" -f $k, $bmp.Width, $bmp.Height, $u; $bmp.Dispose()
      $ok = $true; break
    } catch { }
  }
  if (-not $ok) { "{0,-14} MISSING" -f $k }
}
Remove-Item $raw -Recurse -Force
