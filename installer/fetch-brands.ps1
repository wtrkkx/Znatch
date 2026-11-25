param([string]$Out)
# Fetches brand marks from Simple Icons (CC0, https://simpleicons.org): one SVG path per brand, no background.
# Writes brands.json { key: { d: "<svg path>", hex: "RRGGBB" } } for Znatch to draw in the brand colour.
# Brands missing from Simple Icons are left out; Znatch then uses the bundled favicon PNG.
$ErrorActionPreference = 'Stop'
$base = 'https://cdn.jsdelivr.net/npm/simple-icons@13/icons'
# key = Znatch logo key; slugs tried in order; hex = official brand colour (Simple Icons)
$brands = [ordered]@{
  'duckduckgo'   = @(@('duckduckgo'), 'DE5833')
  'google'       = @(@('google'), '4285F4')
  'bing'         = @(@('microsoftbing', 'bing'), '258FFA')
  'ecosia'       = @(@('ecosia'), '33A852')
  'wikipedia'    = @(@('wikipedia'), '000000')
  'brave'        = @(@('brave'), 'FB542B')
  'startpage'    = @(@('startpage'), '6563FF')
  'qwant'        = @(@('qwant'), '282B2F')
  'mojeek'       = @(@('mojeek'), '7AB648')
  'metager'      = @(@('metager'), 'F47216')
  'swisscows'    = @(@('swisscows'), 'E3051B')
  'chatgpt'      = @(@('openai'), '000000')
  'claude'       = @(@('claude', 'anthropic'), 'D97757')
  'gemini'       = @(@('googlegemini'), '8E75B2')
  'perplexity'   = @(@('perplexity'), '1FB8CD')
  # Microsoft Copilot isn't in Simple Icons; never fall back to GitHub Copilot's mark (another product): its favicon is used
  'copilot'      = @(@('microsoftcopilot'), '0078D4')
  'grok'         = @(@('grok', 'xai'), '000000')
  'deepseek'     = @(@('deepseek'), '4D6BFE')
  'mistral'      = @(@('mistralai'), 'FA520F')
  'discord'      = @(@('discord'), '5865F2')
  'whatsapp'     = @(@('whatsapp'), '25D366')
  'messenger'    = @(@('messenger'), '00B2FF')
  'telegram'     = @(@('telegram'), '26A5E4')
  'spotify'      = @(@('spotify'), '1ED760')
  'youtubemusic' = @(@('youtubemusic'), 'FF0000')
  'applemusic'   = @(@('applemusic'), 'FA243C')
  'twitch'       = @(@('twitch'), '9146FF')
  'tor'          = @(@('torproject', 'torbrowser'), '7E4798')
}
$result = [ordered]@{}
foreach ($k in $brands.Keys) {
  $slugs, $hex = $brands[$k]
  $found = $false
  foreach ($s in $slugs) {
    try {
      $svg = (Invoke-WebRequest "$base/$s.svg" -UseBasicParsing -TimeoutSec 15).Content
      if ($svg -is [byte[]]) { $svg = [Text.Encoding]::UTF8.GetString($svg) }
      $m = [regex]::Match($svg, '<path d="([^"]+)"')
      # keep only path syntax characters: the data goes into the app, never as markup
      if ($m.Success -and $m.Groups[1].Value -match '^[MmLlHhVvCcSsQqTtAaZz0-9eE\.\-\+, ]+$') {
        $result[$k] = [ordered]@{ d = $m.Groups[1].Value; hex = $hex; slug = $s }
        "{0,-14} {1,-18} {2} chars" -f $k, $s, $m.Groups[1].Value.Length; $found = $true; break
      }
    } catch { }
  }
  if (-not $found) { "{0,-14} (none - keeps favicon)" -f $k }
}
$result | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $Out 'brands.json') -Encoding utf8
