[CmdletBinding()]
param(
    [string]$Repository = 'surgar04/hoyotool',
    [string]$BundleDirectory,
    [switch]$UseGitCredential
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (!$BundleDirectory) { $BundleDirectory = Join-Path $root 'artifacts\resource-bundle' }
$pack = Get-Content -LiteralPath (Join-Path $BundleDirectory 'resource-pack.json') -Raw | ConvertFrom-Json
$archive = (Resolve-Path -LiteralPath (Join-Path $BundleDirectory $pack.asset)).Path
if ($pack.product -ne 'HoYoTool' -or $pack.asset -ne 'hoyotool-resources.zip' -or $pack.sha256 -notmatch '^[0-9a-f]{64}$' -or
    $pack.tag -cne ('resources-' + $pack.sha256.Substring(0,24)) -or (Get-Item -LiteralPath $archive).Length -ne $pack.size -or
    (Get-FileHash -LiteralPath $archive).Hash -ine $pack.sha256 -or $Repository -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') {
    throw 'Invalid resource bundle.'
}

$token = $env:GH_TOKEN
if (!$token -and $UseGitCredential) {
    $env:GIT_TERMINAL_PROMPT='0'
    $env:GCM_INTERACTIVE='Never'
    $result = "protocol=https`nhost=github.com`npath=$Repository.git`n`n" | git -c credential.interactive=false credential fill 2>$null
    $line = $result | Where-Object { $_ -like 'password=*' } | Select-Object -First 1
    if ($line) { $token = $line.Substring(9) }
    $result = $null
}
if (!$token) { throw 'A GitHub repository credential is required.' }
$client = [Net.Http.HttpClient]::new()
$client.Timeout = [TimeSpan]::FromMinutes(45)
$client.DefaultRequestHeaders.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer',$token)
$client.DefaultRequestHeaders.UserAgent.ParseAdd('HoYoTool-ResourcePublisher/1.0')
$client.DefaultRequestHeaders.Accept.ParseAdd('application/vnd.github+json')
$client.DefaultRequestHeaders.Add('X-GitHub-Api-Version','2022-11-28')
$api = "https://api.github.com/repos/$Repository"

function Invoke-Api([string]$Method,[string]$Uri,$Body=$null,[switch]$AllowNotFound) {
    $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::new($Method),$Uri)
    try {
        if ($null -ne $Body) { $request.Content = [Net.Http.StringContent]::new((ConvertTo-Json -InputObject $Body -Compress),[Text.Encoding]::UTF8,'application/json') }
        $response=$client.SendAsync($request).GetAwaiter().GetResult()
        try {
            $status=[int]$response.StatusCode
            if ($status -eq 404 -and $AllowNotFound) { return $null }
            if (!$response.IsSuccessStatusCode) { throw "GitHub resource operation failed (HTTP $status)." }
            $json=$response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            if ($json) { return ($json | ConvertFrom-Json) }
        } finally { $response.Dispose() }
    } finally { $request.Dispose() }
}

try {
    $release=Invoke-Api 'GET' "$api/releases/tags/$($pack.tag)" -AllowNotFound
    if (!$release) {
        # 已知标签的草稿可被恢复；正式版本附件始终保持不可变。
        $release=@(Invoke-Api 'GET' "$api/releases?per_page=100") | Where-Object tag_name -CEQ $pack.tag | Select-Object -First 1
    }
    if (!$release) {
        $release=Invoke-Api 'POST' "$api/releases" @{tag_name=$pack.tag;target_commitish='main';name="HoYoTool resources $($pack.tag)";
            body="Versioned HoYoTool resource pack. SHA-256: $($pack.sha256)";draft=$true;prerelease=$true;make_latest='false'}
    }
    $existing=@($release.assets | Where-Object name -CEQ $pack.asset) | Select-Object -First 1
    $valid = $existing -and $existing.state -eq 'uploaded' -and $existing.size -eq $pack.size -and $existing.digest -eq "sha256:$($pack.sha256)"
    if (!$valid) {
        if (!$release.draft) { throw 'Published resource attachment differs from the immutable manifest.' }
        if ($existing) { Invoke-Api 'DELETE' "$api/releases/assets/$($existing.id)" | Out-Null }
        Write-Host "Uploading $($pack.asset) ($($pack.size) bytes) to $($pack.tag)."
        $upload="https://uploads.github.com/repos/$Repository/releases/$($release.id)/assets?name=$($pack.asset)"
        $file=[IO.File]::OpenRead($archive)
        $content=[Net.Http.StreamContent]::new($file,256KB)
        $content.Headers.ContentType=[Net.Http.Headers.MediaTypeHeaderValue]::new('application/zip')
        $content.Headers.ContentLength=$file.Length
        try {
            $response=$client.PostAsync($upload,$content).GetAwaiter().GetResult()
            try {
                if (!$response.IsSuccessStatusCode) { throw "Resource upload failed (HTTP $([int]$response.StatusCode))." }
                $uploaded=$response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
                if ($uploaded.state -ne 'uploaded' -or $uploaded.size -ne $pack.size -or $uploaded.digest -ne "sha256:$($pack.sha256)") {
                    throw 'Uploaded resource attachment failed GitHub digest verification.'
                }
            } finally { $response.Dispose() }
        } finally { $content.Dispose(); $file.Dispose() }
    }
    if ($release.draft) { Invoke-Api 'PATCH' "$api/releases/$($release.id)" @{draft=$false;prerelease=$true;make_latest='false'} | Out-Null }
    $published=Invoke-Api 'GET' "$api/releases/tags/$($pack.tag)"
    if ($published.draft -or !(@($published.assets | Where-Object { $_.name -eq $pack.asset -and $_.state -eq 'uploaded' -and
        $_.size -eq $pack.size -and $_.digest -eq "sha256:$($pack.sha256)" }).Count)) { throw 'Resource publication verification failed.' }
    Write-Host "Published and verified: https://github.com/$Repository/releases/tag/$($pack.tag)"
} finally { $client.Dispose(); $token=$null }
